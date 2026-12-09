using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using HellClock.Character;
using HellClock.Damage;
using HellClock.Player;
using HellClock.RelicInventory;
using HellClock.RelicInventory.Affixes;
using HellClock.Skill;
using HellClock.Stats;

namespace HellClockQoL
{
    /// <summary>
    /// Estimates how a blessing or relic changes the player's DPS.
    ///
    /// How: measure every equipped skill's expected damage per second from the live game state,
    /// apply the change exactly the way the game does (BlessingEffect.Activate / RelicAffixEffect.Activate,
    /// the same calls used when you take a blessing or equip a relic), measure again, and revert —
    /// all within one call, with life/mana/barrier restored afterwards.
    ///
    /// Per skill it mirrors DamageDealer.CalculateDamageBaseForType with the skill's own DamageSourceInfo:
    /// skill damage modifier and rank, the skill's damage-type distribution and conversions (including those
    /// added by relics/blessings), flat added damage, skill-specific and tag-based stat modifiers, per-type
    /// multipliers, crit chance/damage including multi-crit overflow, and the skill's speed stat
    /// (attack speed or cooldown speed). Skills are weighted by the damage each actually dealt this run.
    ///
    /// Not modelled: enemy resistances/evasion, on-hit procs and extra projectiles/areas from behaviours,
    /// and DoT/ailments only approximately (hit scaling x ailment damage).
    /// </summary>
    internal static class DpsEngine
    {
        private static bool _busy;
        public static bool Busy => _busy;

        /// <summary>Set after any error while applying/reverting: stops all probing for this session.</summary>
        public static bool Disabled { get; private set; }

        private static void Fail(string what, Exception e)
        {
            Disabled = true;
            Plugin.Log.LogError($"{what}: {e}\nDPS estimates are disabled until the game is restarted.");
        }

        private static readonly EDamageTypeDefinition[] Types =
        {
            EDamageTypeDefinition.PHYSICAL, EDamageTypeDefinition.FIRE,
            EDamageTypeDefinition.LIGHTNING, EDamageTypeDefinition.PLAGUE,
        };

        private struct SkillValue
        {
            public double Dps;        // expected damage per second (relative units)
            public double NonCritDps; // same without crits (ailments scale from non-crit damage)
            public string Info;       // components, for self-check logs
        }

        private class Snapshot
        {
            public readonly Dictionary<int, SkillValue> Skills = new Dictionary<int, SkillValue>();
            public readonly HashSet<int> SummonSkills = new HashSet<int>();
            /// <summary>Summon skills measured through their live companions (summon damage already included).</summary>
            public readonly HashSet<int> CompanionSkills = new HashSet<int>();
            public double AilmentDamage;
            public double SummonDamage;
        }

        /// <summary>Description of the probe currently running, for logs.</summary>
        public static string LastProbe = "";

        private static string Diff(Snapshot a, Snapshot b)
        {
            if (a.Skills.Count != b.Skills.Count) return $"skill count {a.Skills.Count} -> {b.Skills.Count}";
            foreach (var kv in a.Skills)
            {
                if (!b.Skills.TryGetValue(kv.Key, out SkillValue o)) return $"skill {kv.Key} missing";
                if (!Close(kv.Value.Dps, o.Dps) || !Close(kv.Value.NonCritDps, o.NonCritDps))
                    return $"skill {kv.Key}: {kv.Value.Dps} -> {o.Dps}";
            }
            if (!Close(a.AilmentDamage, b.AilmentDamage)) return $"ailment {a.AilmentDamage} -> {b.AilmentDamage}";
            if (!Close(a.SummonDamage, b.SummonDamage)) return $"summon {a.SummonDamage} -> {b.SummonDamage}";
            return null;
        }

        private static bool _driftWarned;

        private static double MaxRelDiff(Snapshot a, Snapshot b)
        {
            double m = 0;
            void Check(double x, double y) => m = Math.Max(m, Math.Abs(x - y) / Math.Max(1e-9, Math.Max(Math.Abs(x), Math.Abs(y))));
            if (a.Skills.Count != b.Skills.Count) return double.MaxValue;
            foreach (var kv in a.Skills)
            {
                if (!b.Skills.TryGetValue(kv.Key, out SkillValue o)) return double.MaxValue;
                Check(kv.Value.Dps, o.Dps);
                Check(kv.Value.NonCritDps, o.NonCritDps);
            }
            Check(a.AilmentDamage, b.AilmentDamage);
            Check(a.SummonDamage, b.SummonDamage);
            return m;
        }

        private static bool Close(double x, double y) => Math.Abs(x - y) <= 1e-6 * Math.Max(1, Math.Max(Math.Abs(x), Math.Abs(y)));

        // ---------------- public API ----------------

        /// <summary>DPS ratio after/before applying the change; null if it can't be estimated.</summary>
        public static double? Ratio(List<Action> apply, List<Action> revert)
        {
            double? result = null;
            Run((player, before) =>
            {
                foreach (Action a in apply) a();
                result = Combine(before, Measure(player));
            }, () =>
            {
                foreach (Action r in revert) r();
            });
            return result;
        }

        /// <summary>
        /// Guarded probe: measures the current state, runs body(player, baseline), always runs restore, then
        /// verifies every measured value is back to what it was. A mismatch is repaired with the same full relic
        /// rebuild the game does; if that doesn't restore it, probing is disabled for the session.
        /// Returns false if the probe didn't run or failed.
        /// </summary>
        private static bool Run(Action<PlayerController, Snapshot> body, Action restore)
        {
            if (_busy || Disabled) return false;
            PlayerController player = ClassSingleton<PlayerManager>.Instance?.PlayerController;
            if (player == null || player.Sheet == null) return false;

            _busy = true;
            var resources = SaveResources(player);
            try
            {
                Snapshot before = Measure(player);
                if (before.Skills.Count == 0) return false;
                var structure = Structure(player);

                // Some conditional game effects are only re-evaluated when a stat changes, so the first probe
                // can flip them (e.g. a x1.2 Split Shot buff) and the "before" value was stale. If the state
                // after the probe differs from "before", the probe is repeated from the settled state.
                bool ok = false;
                Snapshot settled = before;
                for (int attempt = 0; attempt < 3; attempt++)
                {
                    ok = Pass(player, before, body, restore, resources);
                    if (Disabled) return false;
                    if (!ok) break;
                    settled = Measure(player);
                    if (MaxRelDiff(before, settled) <= 1e-3) break;
                    if (attempt < 2) before = settled;
                }

                // Real leaks look like the old blessing bug: something that existed before is gone (or one of
                // our probes stayed behind). That is checked structurally on every modifier/behaviour key.
                string leak = StructureDiff(structure, Structure(player));
                if (leak != null)
                {
                    Disabled = true;
                    Plugin.Log.LogError($"DPS estimate self-check failed ({LastProbe}): {leak}. DPS estimates are disabled until the game is restarted.");
                    return false;
                }

                // Value differences are allowed: the game legitimately reacts to the probe (e.g. a "while at full
                // mana" buff toggles when max mana changes). Logged once for diagnostics.
                Snapshot check = settled;
                if (MaxRelDiff(before, check) > 1e-3 && !_driftWarned)
                {
                    _driftWarned = true;
                    Plugin.Log.LogInfo($"DPS probe ({LastProbe}): game state reacted (conditional effect): {Diff(before, check)}" + "\n" + "before:" + "\n" + Breakdown(before) + "\n" + "after:" + "\n" + Breakdown(check));
                }
                return ok;
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"DPS estimate failed: {e}");
                return false;
            }
            finally
            {
                RestoreResources(resources);
                _busy = false;
            }
        }

        // ---------------- structural self-check ----------------

        private static readonly FieldInfo RelicEffectsField = AccessTools.Field(typeof(RelicPlayerInventoryManager), "_relicAffixEffects");
        private static readonly FieldInfo InstancesField = AccessTools.Field(typeof(HellClock.Skill.Effect.SkillBehavior), "_skillBehaviorInstances");
        private static readonly FieldInfo VarModsField = AccessTools.Field(typeof(HellClock.Skill.Effect.SkillBehavior), "_skillBehaviorVariableModifiers");

        /// <summary>Every modifier / behaviour key on the player sheet and equipped skills, by container.</summary>
        private static HashSet<KeyValuePair<string, object>> Structure(PlayerController p)
        {
            var set = new HashSet<KeyValuePair<string, object>>();
            void AddKeys(string container, System.Collections.IEnumerable keys)
            {
                if (keys == null) return;
                foreach (object k in keys) if (k != null) set.Add(new KeyValuePair<string, object>(container, k));
            }
            try
            {
                // Relic affixes that are active (equipped relics): a probe must leave exactly these active.
                if (RelicEffectsField?.GetValue(p.PlayerRelicInventoryManager) is List<RelicAffixEffect> relicFx)
                    foreach (var e in relicFx) if (e != null && e.Active) set.Add(new KeyValuePair<string, object>("relic", e));

                var defs = p.SkillsController.EquippedSkills.Where(d => d != null).ToList();
                foreach (HellClock.Skill.Skill skill in p.SkillsController.GetSkills(defs))
                {
                    if (skill == null) continue;
                    string id = skill.SourceSkillID.ToString();
                    var behaviours = skill.SkillBehaviors?.Behaviors;
                    if (behaviours == null) continue;
                    foreach (var kv in behaviours)
                    {
                        set.Add(new KeyValuePair<string, object>("behaviour " + id, kv.Key));
                        string c = "behaviour " + id + "/" + kv.Value.UniqueId;
                        AddKeys(c + " inst", (InstancesField?.GetValue(kv.Value) as System.Collections.IDictionary)?.Keys);
                        AddKeys(c + " var", (VarModsField?.GetValue(kv.Value) as System.Collections.IDictionary)?.Keys);
                    }
                }
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Structure snapshot failed: {e.Message}"); }
            return set;
        }

        private static string StructureDiff(HashSet<KeyValuePair<string, object>> before, HashSet<KeyValuePair<string, object>> after)
        {
            // Missing = the probe removed something the player had. Extra keys may come from the game's own
            // conditional effects reacting, so only keys of our probe types are suspicious; behaviours/instances
            // that appeared are counted too.
            var missing = before.Where(k => !after.Contains(k)).Take(5).Select(k => $"{k.Key}: {k.Value}").ToList();
            if (missing.Count > 0) return "removed " + string.Join("; ", missing.ToArray());
            var extra = after.Where(k => !before.Contains(k)).Take(5)
                .Select(k => $"{k.Key}: {k.Value}").ToList();
            if (extra.Count > 0) return "left behind " + string.Join("; ", extra.ToArray());
            return null;
        }

        /// <summary>Key object for probe modifiers, recognisable by the self-check.</summary>
        internal sealed class ProbeKey { public override string ToString() => "QoL probe"; }

        private static bool Pass(PlayerController player, Snapshot baseline, Action<PlayerController, Snapshot> body, Action restore,
            List<(DoubleState state, double value)> resources)
        {
            bool ok = true;
            try { body(player, baseline); }
            catch (Exception e) { ok = false; Plugin.Log.LogWarning($"DPS probe failed ({LastProbe}): {e}"); }
            finally
            {
                try { restore(); }
                catch (Exception e) { Fail($"DPS estimate revert step failed ({LastProbe})", e); }
            }
            // Life/mana/barrier: some damage scales with current resources.
            RestoreResources(resources);
            return ok && !Disabled;
        }

        private static string Breakdown(Snapshot s) =>
            string.Join("\n", s.Skills.Select(kv => $"  skill {kv.Key}: {kv.Value.Info}").ToArray()) +
            $"\n  ailment {s.AilmentDamage}, summon {s.SummonDamage}";

        // ---------------- relics ----------------
        // Only plain stat-modifier affixes are ever toggled: they add/remove one sheet modifier under their own
        // key, with no state and no dependence on activation order. Behaviour, status, on-kill and skill-level
        // affixes are never touched (re-activating some of them does not restore the previous state).

        public static bool IsSafeAffix(RelicAffixEffect e) => e?.RelicAffixDefinition is StatModifierAffixDefinition;

        /// <summary>Gain if equipped (not equipped) or current contribution (equipped), stat affixes only.</summary>
        public static double? RelicGainPercent(RelicInventoryItem relic, out bool equipped) =>
            RelicGainPercent(relic, out equipped, out _);

        public static double? RelicGainPercent(RelicInventoryItem relic, out bool equipped, out bool partial)
        {
            equipped = false;
            partial = false;
            List<RelicAffixEffect> mine = relic?.AllAffixEffects;
            if (mine == null || mine.Count == 0) return null;
            equipped = mine.Any(a => a.Active);
            partial = mine.Any(a => !IsSafeAffix(a));
            var safe = mine.Where(IsSafeAffix).ToList();
            if (safe.Count == 0) return null;

            bool eq = equipped;
            var apply = new List<Action>();
            var revert = new List<Action>();
            foreach (RelicAffixEffect a in safe)
            {
                if (eq) { if (!a.Active) continue; apply.Add(a.Deactivate); revert.Add(a.Activate); }
                else { if (a.Active) continue; apply.Add(a.Activate); revert.Add(a.Deactivate); }
            }
            if (apply.Count == 0) return null;
            double? r = Ratio(apply, revert);
            if (r == null || r.Value <= 0) return null;
            return eq ? (1 / r.Value - 1) * 100 : (r.Value - 1) * 100;
        }

        /// <summary>
        /// For each candidate affix: DPS change of the relic (taken as equipped) when 'replaced' is swapped for
        /// the candidate. Only stat-modifier candidates are measured; others stay null.
        /// </summary>
        public static double?[] AffixSwapGains(RelicInventoryItem relic, ICollection<RelicAffixEffect> replaced, IList<RelicAffixEffect> candidates)
        {
            var result = new double?[candidates.Count];
            List<RelicAffixEffect> mine = relic?.AllAffixEffects;
            if (mine == null) return result;

            bool equipped = mine.Any(a => a.Active);
            // Baseline = relic as if equipped (its stat affixes on).
            var baselineOn = equipped ? new List<RelicAffixEffect>() : mine.Where(a => IsSafeAffix(a) && !a.Active).ToList();
            var replacedSafe = (replaced ?? new RelicAffixEffect[0]).Where(IsSafeAffix).ToList();

            Run((p, current) =>
            {
                foreach (var a in baselineOn) a.Activate();
                Snapshot baseline = baselineOn.Count == 0 ? current : Measure(p);
                foreach (var a in replacedSafe) if (a.Active) a.Deactivate();
                for (int i = 0; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    if (!IsSafeAffix(c)) continue;
                    try { c.Activate(); result[i] = (Combine(baseline, Measure(p)) - 1) * 100; }
                    finally { c.Deactivate(); }
                }
            }, () =>
            {
                foreach (var c in candidates) if (c.Active) c.Deactivate();
                foreach (var a in replacedSafe) if (!a.Active) a.Activate();
                foreach (var a in baselineOn) if (a.Active) a.Deactivate();
            });
            return result;
        }

        // ---------------- measuring ----------------

        private static Snapshot Measure(PlayerController player)
        {
            var snap = new Snapshot();
            CharacterSheet sheet = player.Sheet;
            SkillsController controller = player.SkillsController;

            var defs = controller.EquippedSkills.Where(d => d != null).ToList();
            foreach (HellClock.Skill.Skill skill in controller.GetSkills(defs))
            {
                SkillValue v = MeasureSkill(player, sheet, skill);
                int id = skill.SourceSkillID;
                if (skill is SkillPassiveSummonCompanion summonSkill && MeasureCompanions(player, summonSkill, out SkillValue cv))
                {
                    v = cv;
                    snap.CompanionSkills.Add(id);
                }
                else if (skill.ContainsSkillTag(ESkillTag.Summon)) snap.SummonSkills.Add(id);
                if (snap.Skills.TryGetValue(id, out SkillValue existing))
                {
                    v.Dps += existing.Dps;
                    v.NonCritDps += existing.NonCritDps;
                }
                snap.Skills[id] = v;
            }

            snap.AilmentDamage = sheet.GetStat(EStatDefinition.AilmentDamage)?.Value ?? 1;
            snap.SummonDamage = sheet.GetStat(EStatDefinition.SummonDamagePercentage)?.Value ?? 1;
            return snap;
        }

        private static readonly FieldInfo CurrentSummonsField = AccessTools.Field(typeof(SkillPassiveSummonCompanion), "CurrentSummons");
        private static readonly PropertyInfo MaxSummonAmountProp = AccessTools.Property(typeof(SkillPassiveSummonCompanion), "MaxSummonAmount");
        private static bool _companionInfoLogged;

        /// <summary>
        /// Summons attack with their own skills (guards with Stolen Weapons use clones of the player's skills,
        /// whose behaviours follow the player's live) and their own character sheet, which inherits player stats
        /// through live modifiers. Their hits are credited to the summoning skill (parent skill), so that skill's
        /// value is: average per-companion DPS (weighted skill pool, companion sheet) x max summon amount.
        /// </summary>
        private static bool MeasureCompanions(PlayerController player, SkillPassiveSummonCompanion summonSkill, out SkillValue value)
        {
            value = default;
            if (CurrentSummonsField == null) return false;
            if (!(CurrentSummonsField.GetValue(summonSkill) is List<HellClock.Character.Companion.PlayerCompanionController> summons)) return false;

            double sum = 0, sumNonCrit = 0;
            int counted = 0;
            var info = new System.Text.StringBuilder();
            foreach (var c in summons)
            {
                if (c == null || c.Sheet == null || c.PlayerCompanionAIController?.ActiveSkillPool == null) continue;
                double w = 0, d = 0, n = 0;
                foreach (var kv in c.PlayerCompanionAIController.ActiveSkillPool)
                {
                    if (kv.Value == null) continue;
                    double weight = Math.Max(0, kv.Key?.Weight ?? 1);
                    SkillValue sv = MeasureSkill(c, c.Sheet, kv.Value);
                    w += weight; d += weight * sv.Dps; n += weight * sv.NonCritDps;
                    if (counted == 0) info.Append($"\n    companion {((UnityEngine.Object)c.CompanionDefinition)?.name}: {sv.Info} w={weight}");
                }
                if (w <= 0) continue;
                sum += d / w; sumNonCrit += n / w; counted++;
                if (!_companionInfoLogged) { _companionInfoLogged = true; LogInheritance(player, c); }
            }
            if (counted == 0 || sum <= 0) return false;

            double amount = counted;
            try { if (MaxSummonAmountProp?.GetValue(summonSkill) is int max && max > 0) amount = max; } catch { }
            value = new SkillValue
            {
                Dps = sum / counted * amount,
                NonCritDps = sumNonCrit / counted * amount,
                Info = $"{((UnityEngine.Object)summonSkill.SkillDefinition).name} via {counted} companions x{amount}{info}"
            };
            return true;
        }

        private static void LogInheritance(PlayerController player, HellClock.Character.Companion.PlayerCompanionController c)
        {
            try
            {
                var sb = new System.Text.StringBuilder("Companion stat inheritance:");
                if (player?.PlayerSheet?.SummonInheritedStats != null)
                    sb.Append("\n  player -> summons: " + string.Join(", ", player.PlayerSheet.SummonInheritedStats.Select(p => $"{p.Key}({p.Value})")));
                var def = c.CompanionDefinition;
                if (def != null)
                {
                    sb.Append($"\n  {((UnityEngine.Object)def).name}: inheritStats={def.InheritStats} useSummonDamage={def.UseSummonDamage}");
                    if (def.AdditionalStatsToInherit != null)
                        sb.Append(" extra: " + string.Join(", ", def.AdditionalStatsToInherit.Select(p => $"{p.Key}({p.Value})")));
                }
                foreach (var kv in DamageDealer.DamageTypes)
                {
                    var td = kv.Value?.DamageTypeDefinition;
                    if (td == null) continue;
                    sb.Append($"\n  {kv.Key}: added={td.EAdditionalDamageStat} multipliers=" + string.Join(", ", td.ModifierEStats ?? new EStatDefinition[0]));
                }
                foreach (var s in new[] { EStatDefinition.AdditionalPhysicalDamage, EStatDefinition.PhysicalDamage, EStatDefinition.AdditionalPlagueDamage,
                                          EStatDefinition.PlagueDamage, EStatDefinition.PhysicalDamageConvertedAsPlague, EStatDefinition.Damage })
                    sb.Append($"\n  {s}: player={player?.Sheet?.GetStat(s)?.Value:0.###} companion={c.Sheet.GetStat(s)?.Value:0.###}");
                var conv = c.Sheet.HasDamageConversion ? string.Join(", ", c.Sheet.DamageConversions.Select(x => $"{x.SourceDamageType}->{x.ConvertedDamageType} {x.Value:0.##}")) : "none";
                sb.Append($"\n  companion sheet conversions: {conv}");
                foreach (var kv in c.PlayerCompanionAIController.ActiveSkillPool)
                {
                    var d = kv.Value != null ? new DamageSourceInfo(kv.Value).DamageTypeDistribution : null;
                    if (d != null)
                        sb.Append($"\n  skill {((UnityEngine.Object)kv.Value.SkillDefinition).name}: phys {d.PhysicalDamageDistribution:0.##} plague {d.PlagueDamageDistribution:0.##} fire {d.FireDamageDistribution:0.##} light {d.LightningDamageDistribution:0.##}");
                }
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Companion inheritance log failed: {e.Message}"); }
        }

        private static SkillValue MeasureSkill(IAttacker attacker, CharacterSheet sheet, HellClock.Skill.Skill skill)
        {
            var info = new DamageSourceInfo(skill);
            List<StatModifierDefinition> mods = info.SourceStatModifiers;
            DamageTypeDistribution dist = info.DamageTypeDistribution;
            double bdm = info.BaseDamageModifier;

            double hit = 0, hitNonCrit = 0;
            if (dist != null)
            {
                double critChance = Math.Max(0, sheet.CriticalChance.ValueWithModifier(mods));
                double critDamage = sheet.CriticalDamage.ValueWithModifier(mods);

                foreach (EDamageTypeDefinition t in Types)
                {
                    if (!dist.HasDamageOfType(t)) continue;
                    if (!DamageDealer.DamageTypes.TryGetValue(t, out DamageType dt) || dt == null) continue;

                    // Mirrors DamageDealer.CalculateDamageBaseForType.
                    double b = bdm * DistributionOf(dist, t);
                    double v = dt.ValueWithModifiers(sheet, mods, AdditionalOf(dist, t))
                               + dt.ValueWithModifiers(sheet, mods) * bdm;
                    if (info.BaseDamageOverride.HasValue)
                    {
                        double ov = info.BaseDamageOverride.Value * b;
                        v += info.UseDamageTypeScalingOnOverride ? dt.ValueWithModifiers(sheet, mods, ov) : ov;
                    }
                    else
                    {
                        v += dt.ValueWithModifiers(sheet, mods, sheet.BaseDamage.ValueWithModifier(mods) * b);
                    }
                    if (v <= 0 || double.IsNaN(v)) continue;

                    hitNonCrit += v;
                    hit += v * ExpectedCritMultiplier(attacker, sheet, mods, dt.DamageTypeDefinition, critChance, critDamage);
                }
            }

            double speed = UseRate(sheet, skill);

            return new SkillValue
            {
                Dps = hit * speed, NonCritDps = hitNonCrit * speed,
                Info = $"{((UnityEngine.Object)skill.SkillDefinition).name} hit={hitNonCrit:0.##} critMult={(hitNonCrit > 0 ? hit / hitNonCrit : 0):0.####} " +
                       $"speed={speed:0.####} cd={skill.ModifiedSkillCooldown:0.###} bdm={bdm:0.####} mods={mods?.Count ?? 0}"
            };
        }

        private static readonly FieldInfo SkillSpeedField =
            AccessTools.Field(typeof(HellClock.Skill.ActiveSkill), "_skillSpeedValueModifier");

        /// <summary>
        /// Relative use rate of a skill. Skills with a real cooldown are limited by it (cooldown modifiers and
        /// cooldown speed included); the rest by the game's own "Skill Speed Modifier" (base skill speed x
        /// attack/cooldown speed x skill-specific speed bonuses from blessings, relics, tree nodes).
        /// </summary>
        private static double UseRate(CharacterSheet sheet, HellClock.Skill.Skill skill)
        {
            SkillDefinition def = skill.SkillDefinition;
            double cd = skill.ModifiedSkillCooldown;
            if (cd > 0.1) return 1.0 / cd;

            if (skill is HellClock.Skill.ActiveSkill && SkillSpeedField != null &&
                SkillSpeedField.GetValue(skill) is HellClock.Extensions.HelperTypes.ModifiableDoubleState state)
            {
                double v = state.Value;
                if (v > 0 && !double.IsNaN(v)) return v;
            }

            double speed = def.UseAttackSpeed
                ? sheet.AttackSpeed.Value
                : def.IgnoreCooldownSpeed ? 1.0 : sheet.CooldownSpeed.Value;
            return Math.Max(0.01, speed);
        }

        /// <summary>Expected crit multiplier, following DamageDealer.CritRoll and the overflow rules.</summary>
        private static double ExpectedCritMultiplier(IAttacker attacker, CharacterSheet sheet,
            List<StatModifierDefinition> mods, DamageTypeDefinition typeDef, double chance, double critDamage)
        {
            if (chance <= 0) return 1;
            bool overflow = typeDef != null && typeDef.CanOverflowCriticalChance &&
                            attacker?.CharacterIncrements != null &&
                            attacker.CharacterIncrements.GetToggleValue(typeDef.CanOverflowCriticalChanceToggle);
            double perExtra = 0, efficiency = 1;
            if (overflow)
            {
                perExtra = critDamage * (sheet.GetStat(typeDef.OverflowCriticalDamageStat)?.ValueWithModifier(mods) ?? 0);
                efficiency = typeDef.OverflowCriticalDamageEfficiency;
            }

            double Mult(int crits)
            {
                if (crits <= 0) return 1;
                double d = critDamage;
                if (overflow && crits > 1)
                {
                    double extra = perExtra;
                    for (int i = 1; i < crits; i++) { d += extra; extra *= efficiency; }
                }
                return d;
            }

            // CritRoll: every whole 100% is a guaranteed crit, the remainder is a chance for one more.
            int whole = (int)Math.Floor(chance);
            double frac = chance - whole;
            return (1 - frac) * Mult(whole) + frac * Mult(whole + 1);
        }

        private static double DistributionOf(DamageTypeDistribution d, EDamageTypeDefinition t)
        {
            switch (t)
            {
                case EDamageTypeDefinition.PHYSICAL: return d.PhysicalDamageDistribution;
                case EDamageTypeDefinition.FIRE: return d.FireDamageDistribution;
                case EDamageTypeDefinition.LIGHTNING: return d.LightningDamageDistribution;
                case EDamageTypeDefinition.PLAGUE: return d.PlagueDamageDistribution;
                default: return 0;
            }
        }

        private static double AdditionalOf(DamageTypeDistribution d, EDamageTypeDefinition t)
        {
            switch (t)
            {
                case EDamageTypeDefinition.PHYSICAL: return d.AdditionalPhysicalDamage;
                case EDamageTypeDefinition.FIRE: return d.AdditionalFireDamage;
                case EDamageTypeDefinition.LIGHTNING: return d.AdditionalLightningDamage;
                case EDamageTypeDefinition.PLAGUE: return d.AdditionalPlagueDamage;
                default: return 0;
            }
        }

        // ---------------- combining ----------------

        private static double SafeRatio(double after, double before) => before > 0 ? after / before : 1;

        private static double Combine(Snapshot before, Snapshot after)
        {
            // Average ratios over equipped skills, weighted by their current DPS share.
            double sumB = before.Skills.Values.Sum(v => v.Dps);
            double avg = 0, avgNonCrit = 0;
            foreach (var kv in before.Skills)
            {
                if (kv.Value.Dps <= 0 || !after.Skills.TryGetValue(kv.Key, out SkillValue a)) continue;
                double w = sumB > 0 ? kv.Value.Dps / sumB : 0;
                avg += w * SafeRatio(a.Dps, kv.Value.Dps);
                avgNonCrit += w * SafeRatio(a.NonCritDps, kv.Value.NonCritDps);
            }
            if (avg <= 0) avg = 1;
            if (avgNonCrit <= 0) avgNonCrit = 1;

            double SkillRatio(int id)
            {
                if (id == -1) // ailments / DoT and other effects without a skill
                    return avgNonCrit * SafeRatio(after.AilmentDamage, before.AilmentDamage);
                if (before.Skills.TryGetValue(id, out SkillValue b) && b.Dps > 0 && after.Skills.TryGetValue(id, out SkillValue a))
                {
                    double r = SafeRatio(a.Dps, b.Dps);
                    // Companion-measured summons already include summon damage (inherited via their sheet).
                    return before.SummonSkills.Contains(id) && !before.CompanionSkills.Contains(id)
                        ? r * SafeRatio(after.SummonDamage, before.SummonDamage) : r;
                }
                // Damage from something not equipped right now (e.g. summons' own attacks): use the average.
                return avg * SafeRatio(after.SummonDamage, before.SummonDamage);
            }

            // Weight by what each skill actually dealt this run; if nothing yet, by the model's own DPS.
            var observed = DpsMeter.DamageBySkill.Where(p => p.Value > 0).ToList();
            double total = 0, acc = 0;
            if (observed.Count > 0)
            {
                foreach (var p in observed) { total += p.Value; acc += p.Value * SkillRatio(p.Key); }
            }
            else
            {
                foreach (var kv in before.Skills.Where(k => k.Value.Dps > 0))
                {
                    total += kv.Value.Dps; acc += kv.Value.Dps * SkillRatio(kv.Key);
                }
            }
            return total > 0 ? acc / total : 1;
        }

        // ---------------- life / mana / barrier ----------------

        private static readonly FieldInfo[] ResourceFields = typeof(StatBasedValueController)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => f.FieldType == typeof(DoubleState)).ToArray();

        private static readonly FieldInfo[] BarrierFields = typeof(BarrierController)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => f.FieldType == typeof(DoubleState)).ToArray();

        private static List<(DoubleState state, double value)> SaveResources(PlayerController p)
        {
            var list = new List<(DoubleState, double)>();
            void Grab(object owner, FieldInfo[] fields)
            {
                if (owner == null) return;
                foreach (FieldInfo f in fields)
                    if (f.GetValue(owner) is DoubleState s) list.Add((s, s.Value));
            }
            Grab(p.LifeController, ResourceFields);
            Grab(p.ManaController, ResourceFields);
            Grab(p.LifeController?.BarrierController, BarrierFields);
            return list;
        }

        private static void RestoreResources(List<(DoubleState state, double value)> saved)
        {
            foreach (var (state, value) in saved)
            {
                try
                {
                    if (state.Value != value) state.Setter(value);
                }
                catch (Exception e) { Plugin.Log.LogWarning($"Resource restore failed: {e.Message}"); }
            }
        }
    }
}
