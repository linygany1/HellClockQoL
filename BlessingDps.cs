using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using HellClock.Blessings;
using HellClock.Player;
using HellClock.Skill.Effect;
using HellClock.Stats;

namespace HellClockQoL
{
    /// <summary>Remembers the estimated DPS change of each shown blessing card.</summary>
    internal static class BlessingDps
    {
        public static readonly Dictionary<BlessingCard, string> Labels = new Dictionary<BlessingCard, string>();
        public static readonly Dictionary<BlessingCard, string> BuildTags = new Dictionary<BlessingCard, string>();

        public static void Update(BlessingCard card, BlessingEffect effect)
        {
            if (DpsEngine.Busy) return;
            Labels.Remove(card);
            BuildTags.Remove(card);
            if (Plugin.BuildProfileEnabled.Value && effect != null)
            {
                string tag = BuildProfile.CardTag(effect);
                if (tag != null) BuildTags[card] = tag;
            }
            if (!Plugin.BlessingDpsEnabled.Value || effect == null) return;

            _lastRankOnly = false;
            _lastMechanics = null;
            double? gain = Estimate(effect);
            string note = _lastRankOnly ? "только ранг навыка" : "";
            if (_lastMechanics != null) note = (note.Length > 0 ? note + "; " : "") + "изменение механики не учтено";
            if (gain != null) Labels[card] = Format(gain.Value, note);
            string defName = effect.BlessingDefinition != null ? ((UnityEngine.Object)effect.BlessingDefinition).name : "-";
            Plugin.Log.LogInfo($"[Blessing DPS] {effect.GetType().Name}/{effect.BlessingDefinition?.GetType().Name ?? "-"} {defName} value={(effect.BlessingDefinition != null ? effect.Value : 0):0.###}: " +
                               (gain == null ? "not estimated" : $"{gain.Value:+0.00;-0.00}%{(_lastRankOnly ? " (rank only)" : "")}{(_lastMechanics != null ? " mechanics changed: " + _lastMechanics : "")}"));
        }

        private static double? Estimate(BlessingEffect effect)
        {
            // A relic offered as a blessing: evaluate the relic itself.
            if (effect is RelicTreasureBlessingEffect relicEffect)
            {
                DpsEngine.LastProbe = "relic blessing";
                return DpsEngine.RelicGainPercent(relicEffect.RelicInventoryItem, out _);
            }

            PlayerController player = ClassSingleton<PlayerManager>.Instance?.PlayerController;
            if (player == null) return null;
            BlessingDefinition def = effect.BlessingDefinition;
            if (def == null) return null; // nightmare rolls, treasures without a definition

            var apply = new List<Action>();
            var revert = new List<Action>();

            // Decide by the definition, not the effect class: foundation, miracle and skill-deck effects all
            // apply their definition's bonus.
            if (def is StatModifierBlessingDefinition)
            {
                // Sheet modifiers keyed by this (not yet owned) effect's unique InstanceKey: nothing shared.
                bool added = false;
                apply.Add(() => { def.ActivateBonus(player, effect); added = true; });
                revert.Add(() => { if (added) def.DeactivateBonus(player, effect); });
            }
            else if (def is SkillBlessingDefinition sdef)
            {
                // Never call the game's Activate/Deactivate here (the behaviour instance is keyed by the
                // definition, so removing a probe could remove a copy the player already owns). The same
                // operations are replayed with our own keys and removed symmetrically.
                bool behaviour = false;
                try { behaviour = AddBehaviourProbe(sdef, effect, player, apply, revert); }
                catch (Exception e) { Plugin.Log.LogWarning($"Skill blessing probe setup failed: {e}"); }
                _lastRankOnly = !behaviour;
            }
            else
            {
                return null; // passive-skill blessings and anything unknown: not estimated
            }

            // Skill-deck blessings also raise the source skill's rank (own unique key).
            if (effect is SkillDeckBlessingEffect deck && deck.SourceSkill != null)
            {
                var skill = player.SkillsController.GetSkill(deck.SourceSkill.HashID);
                int increment = HellClock.Constants.BlessingConfig.GetSkillBlessingRankModifierIncrement(effect);
                if (skill != null && increment != 0)
                {
                    object key = new object();
                    bool added = false;
                    apply.Add(() => { skill.AddRankModifier(key, new Modifier(increment, EModifierType.Additive)); added = true; });
                    revert.Add(() => { if (added) skill.RemoveRankModifier(key); });
                }
            }
            else
            {
                _lastRankOnly = false;
            }

            if (apply.Count == 0) return null;

            // Detect mechanic changes (projectile count, bounces, summons...) that the DPS model can't value.
            Dictionary<string, double> mechBefore = null;
            _lastMechanics = null;
            apply.Insert(0, () => mechBefore = MechanicValues(player));
            apply.Add(() =>
            {
                var after = MechanicValues(player);
                var changed = new List<string>();
                foreach (var kv in after)
                    if (!mechBefore.TryGetValue(kv.Key, out double b) || Math.Abs(b - kv.Value) > 1e-6) changed.Add(kv.Key);
                if (changed.Count > 0) _lastMechanics = string.Join(", ", changed.ToArray());
            });

            DpsEngine.LastProbe = $"{effect.GetType().Name}/{def.GetType().Name} {((UnityEngine.Object)def).name}";
            double? r = DpsEngine.Ratio(apply, revert);
            return r == null ? (double?)null : (r.Value - 1) * 100;
        }

        private static bool _lastRankOnly;
        private static string _lastMechanics;

        private static readonly FieldInfo DoubleModsField = AccessTools.Field(typeof(SkillValueModifiers), "_doubleModifiers");
        private static readonly FieldInfo ToggleModsField = AccessTools.Field(typeof(SkillValueModifiers), "_toggleModifiers");
        // Already part of the DPS model.
        private static readonly HashSet<string> Modelled = new HashSet<string> { "Damage Modifier", "Skill Speed Modifier", "Cooldown Modifier" };

        private static Dictionary<string, double> MechanicValues(PlayerController player)
        {
            var result = new Dictionary<string, double>();
            var controller = player.SkillsController;
            var defs = new List<HellClock.Skill.SkillDefinition>();
            foreach (var d in controller.EquippedSkills) if (d != null) defs.Add(d);
            foreach (var skill in controller.GetSkills(defs))
            {
                var mods = skill?.SkillValueModifiers;
                if (mods == null) continue;
                string prefix = ((UnityEngine.Object)skill.SkillDefinition).name + ": ";
                if (DoubleModsField?.GetValue(mods) is Dictionary<string, HellClock.Extensions.HelperTypes.ModifiableDoubleState> dbl)
                    foreach (var kv in dbl)
                        if (!Modelled.Contains(kv.Key) && kv.Value != null) result[prefix + kv.Key] = kv.Value.Value;
                if (ToggleModsField?.GetValue(mods) is Dictionary<string, Dictionary<object, bool>> tgl)
                    foreach (var kv in tgl)
                        result[prefix + kv.Key] = mods.GetToggleValue(kv.Key) ? 1 : 0;
            }
            return result;
        }

        private static readonly Func<SkillBlessingDefinition, object> GetBehaviourKey =
            d => AccessTools.Property(typeof(SkillBlessingDefinition), "SkillBehaviorKey").GetValue(d, null);
        private static readonly FieldInfo ModTypeField = AccessTools.Field(typeof(SkillBlessingDefinition), "_eModifierType");
        private static readonly FieldInfo ExtraVarsField = AccessTools.Field(typeof(SkillBlessingDefinition), "_additionalVariablesConfig");
        private static readonly MethodInfo GetOverridesMethod = AccessTools.Method(typeof(SkillBlessingDefinition), "GetVariableOverrides");
        private static readonly MethodInfo CanShowExtraMethod = AccessTools.Method(typeof(SkillBlessingDefinition), "CanShowAdditionalVariables");

        /// <summary>Mirrors SkillBlessingDefinition.ActivateBonus with private keys. Returns true if anything was queued.</summary>
        private static bool AddBehaviourProbe(SkillBlessingDefinition def, BlessingEffect effect, PlayerController player,
            List<Action> apply, List<Action> revert)
        {
            if (def == null) return false;
            object bKey = GetBehaviourKey(def);
            SkillBehaviorData data = def.BehaviorData;
            if (bKey == null || data == null) return false;
            var modType = (EModifierType)ModTypeField.GetValue(def);
            string rollVar = def.RollVariableName;
            bool addInstance = !def.IsAffixBlessing || def.IsProxyBlessing;
            var extras = def.IsProxyBlessing && (bool)CanShowExtraMethod.Invoke(def, null)
                ? ExtraVarsField.GetValue(def) as List<AdditionalVariableConfig> : null;

            List<HellClock.Skill.Skill> skills = def.GetAffectedSkills(player);
            if (skills == null) return false;
            bool any = false;
            for (int i = 0; i < skills.Count; i++)
            {
                var skill = skills[i];
                if (skill?.SkillBehaviors == null) continue;
                var behaviours = skill.SkillBehaviors;
                behaviours.Behaviors.TryGetValue(bKey, out SkillBehavior existing);
                // Affix blessings only modify a behaviour granted by a relic; nothing to do without it.
                if (!addInstance && existing == null) continue;
                // Keep the behaviour's character-effect state exactly as it is now.
                bool useChar = existing != null ? existing.UsingCharacterEffects : i == 0;
                var overrides = (VariableOverrides)GetOverridesMethod.Invoke(def, new object[] { effect });

                object instKey = new object(), modKey = new object();
                var extraKeys = new List<object>();
                bool instAdded = false;
                apply.Add(() =>
                {
                    if (addInstance)
                    {
                        behaviours.Add(bKey, data, new SkillBehaviorInstance(instKey, overrides), useChar);
                        instAdded = true;
                    }
                    behaviours.AddBehaviorVariableModifier(bKey, new SkillBehaviorVariableModifier(modKey, rollVar, effect.Value, modType), useChar);
                    if (extras != null)
                        foreach (var cfg in extras)
                        {
                            object k = new object();
                            extraKeys.Add(k);
                            behaviours.AddBehaviorVariableModifier(bKey, new SkillBehaviorVariableModifier(k, cfg.VariableName, cfg.Value, cfg.ModifierType), useChar);
                        }
                });
                revert.Add(() =>
                {
                    // Modifiers first: removing our instance may drop the whole behaviour.
                    foreach (object k in extraKeys) behaviours.RemoveBehaviorVariableModifier(bKey, k, useChar);
                    behaviours.RemoveBehaviorVariableModifier(bKey, modKey, useChar);
                    if (instAdded) behaviours.Remove(bKey, instKey, useChar);
                });
                any = true;
            }
            return any;
        }


        public static string Format(double gain, string suffix = "")
        {
            // Second, dimmer line; Overlay draws it with a smaller font.
            string note = string.IsNullOrEmpty(suffix) ? "" : $"\n<color=#B8B8B8>{suffix}</color>";
            if (Math.Abs(gain) < 0.05) return "<color=#9a9a9a>DPS без изменений</color>" + note;
            string color = gain > 0 ? "#7CFC6A" : "#FF6A6A";
            return $"<color={color}><b>{gain:+0.0;-0.0}% DPS</b></color>{note}";
        }
    }

    [HarmonyPatch(typeof(BlessingCard), nameof(BlessingCard.Setup))]
    internal static class BlessingCardSetupPatch
    {
        private static void Postfix(BlessingCard __instance, BlessingEffect blessingEffect)
        {
            try { BlessingDps.Update(__instance, blessingEffect); }
            catch (Exception e) { Plugin.Log.LogWarning($"Blessing DPS estimate failed: {e}"); }
        }
    }
}
