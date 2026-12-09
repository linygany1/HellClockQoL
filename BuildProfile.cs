using System;
using System.Collections.Generic;
using System.IO;
using BepInEx;
using HellClock.Blessings;
using HellClock.RelicInventory;

namespace HellClockQoL
{
    /// <summary>
    /// Build priorities from a text file (BepInEx/config/HellClockQoL.build.txt): which blessings to take,
    /// banish or avoid, and which imbue / corruption modifiers are wanted per relic size.
    /// Names are the game's internal asset names (the same ids maxroll planners use).
    /// </summary>
    internal static class BuildProfile
    {
        public static string Name = "";
        private static readonly Dictionary<string, int> Priority = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> Banish = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> Avoid = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> Relics = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> RelicGood = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, string> RelicBad = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, HashSet<string>> Imbue = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        public static string FilePath => Path.Combine(Paths.ConfigPath, "HellClockQoL.build.txt");

        public static void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) File.WriteAllText(FilePath, DefaultProfile, System.Text.Encoding.UTF8);
                else
                {
                    // Upgrade the bundled default profile (only if it is the bundled one: marker line present).
                    string old = File.ReadAllText(FilePath, System.Text.Encoding.UTF8);
                    if (old.Contains("maxroll fr6lfu0x") && !old.Contains(DefaultVersionMarker))
                    {
                        File.WriteAllText(FilePath + ".bak", old, System.Text.Encoding.UTF8);
                        File.WriteAllText(FilePath, DefaultProfile, System.Text.Encoding.UTF8);
                        Plugin.Log.LogInfo("Build profile updated to the new default (old copy: HellClockQoL.build.txt.bak).");
                    }
                }
                Parse(File.ReadAllLines(FilePath, System.Text.Encoding.UTF8));
                Plugin.Log.LogInfo($"Build profile '{Name}': {Priority.Count} priority, {Banish.Count} banish, {Avoid.Count} avoid, {Imbue.Count} imbue lists.");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"Build profile load failed: {e.Message}"); }
        }

        private static void Parse(string[] lines)
        {
            Priority.Clear(); Banish.Clear(); Avoid.Clear(); Imbue.Clear(); Relics.Clear(); RelicGood.Clear(); RelicBad.Clear();
            string section = "";
            int rank = 0;
            foreach (string raw in lines)
            {
                string line = raw.Trim();
                // In [priority], a comment line starts a new group (rank restarts: per skill / foundation).
                if (line.StartsWith("#") && section.Equals("priority", StringComparison.OrdinalIgnoreCase)) { rank = 0; continue; }
                int hash = line.IndexOf('#');
                if (hash >= 0) line = line.Substring(0, hash).Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("[") && line.EndsWith("]")) { section = line.Substring(1, line.Length - 2).Trim(); continue; }

                string note = "";
                int bar = line.IndexOf('|');
                if (bar >= 0) { note = line.Substring(bar + 1).Trim(); line = line.Substring(0, bar).Trim(); }

                if (section.Equals("name", StringComparison.OrdinalIgnoreCase)) Name = line;
                else if (section.Equals("priority", StringComparison.OrdinalIgnoreCase)) { if (!Priority.ContainsKey(line)) Priority[line] = ++rank; }
                else if (section.Equals("banish", StringComparison.OrdinalIgnoreCase)) Banish[line] = note;
                else if (section.Equals("avoid", StringComparison.OrdinalIgnoreCase)) Avoid[line] = note;
                else if (section.Equals("relics", StringComparison.OrdinalIgnoreCase)) Relics[line] = note;
                else if (section.Equals("relic affixes", StringComparison.OrdinalIgnoreCase)) RelicGood[line] = note;
                else if (section.Equals("relic useless", StringComparison.OrdinalIgnoreCase)) RelicBad[line] = note;
                else if (section.StartsWith("imbue", StringComparison.OrdinalIgnoreCase) || section.StartsWith("corrupt", StringComparison.OrdinalIgnoreCase))
                {
                    // [imbue] = any size; [imbue Grand] / [imbue Large] / [imbue Small] / [imbue Exalted]; [corrupt]
                    string key = section.Replace("  ", " ");
                    if (!Imbue.TryGetValue(key, out var set)) Imbue[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(line);
                }
            }
        }

        /// <summary>Tag shown over a blessing card, or null.</summary>
        public static string CardTag(BlessingEffect effect)
        {
            if (effect is RelicTreasureBlessingEffect rt) return RelicTag(rt.RelicInventoryItem);
            string id = effect?.BlessingDefinition != null ? ((UnityEngine.Object)effect.BlessingDefinition).name : null;
            if (string.IsNullOrEmpty(id)) return null;
            if (Avoid.TryGetValue(id, out string an)) return $"<color=#FF6A6A><b>Не брать по билду</b></color>{Note(an)}";
            if (Priority.TryGetValue(id, out int r)) return $"<color=#FFD36A><b>Билд: приоритет {r}</b></color>";
            if (Banish.TryGetValue(id, out string bn)) return $"<color=#FF9A6A><b>Изгнать по билду</b></color>{Note(bn)}";
            return null;
        }

        /// <summary>Tag for a relic (tooltip or relic offered as a blessing), or null.</summary>
        public static string RelicTag(RelicInventoryItem relic)
        {
            if (relic == null || (Relics.Count == 0 && RelicGood.Count == 0 && RelicBad.Count == 0)) return null;
            var lines = new List<string>();
            string baseName = relic.RelicBaseDefinition != null ? ((UnityEngine.Object)relic.RelicBaseDefinition).name : null;
            string main = null;
            if (baseName != null && Relics.TryGetValue(baseName, out string rn))
                main = "<color=#FFD36A><b>Билд: ключевая реликвия</b></color>" + (rn.Length > 0 ? $"\n<color=#B8B8B8>{rn}</color>" : "");

            int good = 0;
            var bad = new List<string>();
            if (relic.AllAffixEffects != null)
                foreach (var e in relic.AllAffixEffects)
                {
                    string id = e?.RelicAffixDefinition != null ? ((UnityEngine.Object)e.RelicAffixDefinition).name : null;
                    if (id == null) continue;
                    if (RelicGood.ContainsKey(id)) good++;
                    if (RelicBad.TryGetValue(id, out string bn) && bn.Length > 0 && !bad.Contains(bn)) bad.Add(bn);
                }
            if (main == null && good > 0)
                main = $"<color=#9BE37A><b>Билд: подходящих модификаторов — {good}</b></color>";
            if (bad.Count > 0)
            {
                string b = "<color=#FF9A6A>Бесполезно для билда: " + string.Join("; ", bad.ToArray()) + "</color>";
                main = main == null ? b : main + "\n" + b;
            }
            return main;
        }

        private static string Note(string n) => string.IsNullOrEmpty(n) ? "" : $"\n<color=#B8B8B8>{n}</color>";

        /// <summary>Is this implicit modifier wanted for this relic size (imbue) or as a corruption?</summary>
        public static bool WantedImplicit(string affixId, ERelicSize size, bool corruption)
        {
            if (string.IsNullOrEmpty(affixId)) return false;
            if (corruption) return In("corrupt", affixId);
            return In("imbue", affixId) || In("imbue " + size, affixId);
        }

        private static bool In(string key, string id) => Imbue.TryGetValue(key, out var s) && s.Contains(id);

        private const string DefaultVersionMarker = "# profile-version: 3";

        public const string DefaultProfile =
@"# profile-version: 3
# Профиль билда для Hell Clock QoL. Имена — внутренние ID игры (как в планировщике maxroll).
# Строка после | — пояснение, показывается на карточке. Порядок в [priority] = приоритет.
# Изменения подхватываются после перезапуска игры.

[name]
Tenkiei — Plague Split Shot T16 (maxroll fr6lfu0x)

[priority]
# Божественное
Faith Miracle - Exu Caveira - Chance of Summon on Kill Blessing
# Сплитшот
Splitshot - Unique Proxy Blessing - Plague Bullets
Splitshot - Unique Blessing - Projectile Amount
Splitshot - General - Projectile Amount Blessing
Splitshot - General - Damage Blessing
# Стража
Summon The Guard - Unique Blessing - Summon Amount
Summon The Guard - General - Summon Amount
Summon The Guard - General - Summon Attack Speed
Summon The Guard - General - Summon Damage
Summon The Guard - Unique Proxy Blessing - Call of the Guard
# Молитва мщения
Prayer of Vengeance - Unique Blessing - Attack and Cooldown Speed
Prayer of Vengeance - General - Critical Damage Blessing
Prayer of Vengeance - Unique Proxy Blessing - Garrison Supplies
# Основы
Force 1 - Elemental Damage - Stat Blessing
Force 2 - Elemental Damage - Stat Blessing
Force 3 - Plague Damage - Stat Blessing
Force 4 - Hits Reduce Plague Res - Skill Blessing
Constitution 1 - Life - Stat Blessing
Constitution 2 - Life - Stat Blessing
Constitution 3 - Life - Stat Blessing
Precision 1 - Critical Chance - Stat Blessing
Precision 2 - Critical Damage - Stat Blessing
Precision 3 - Projectile Skill Damage - Skill Blessing
Precision 4 - Projectile Amount - Stat Blessing

[banish]
Spirit 1 - Mana - Stat Blessing
Splitshot - General - Attack Speed Blessing | 2 из 3: Quick Trigger / Efficient Reload / Deadly Aim
Splitshot - General - Mana Cost Reduction Blessing | 2 из 3: Quick Trigger / Efficient Reload / Deadly Aim
Splitshot - General - Critical Chance Blessing | 2 из 3: Quick Trigger / Efficient Reload / Deadly Aim
Summon The Guard - General - Buff Duration | одно из двух с Quickened Recall
Summon The Guard - General - Cooldown | одно из двух с Prolonged Vigil
Prayer of Vengeance - General - Critical Chance Blessing | только если есть кольцо с крит. шансом

[avoid]
Splitshot - Unique Proxy Blessing - Labaredas | билд не поджигает — потеря урона

[imbue Grand]
Stat - Implicit - Added Plague Damage
Stat - Implicit - Added Phys Damage
Stat - Implicit - Minor Marksman Damage
Stat - Implicit - Major Marksman Damage
Stat - Implicit - Summon Damage
Stat - Implicit - Max Agility Orbs
Stat - Implicit - Projectile Amount

[imbue Exalted]
Stat - Implicit - Added Plague Damage
Stat - Implicit - Added Phys Damage
Stat - Implicit - Minor Marksman Damage
Stat - Implicit - Major Marksman Damage
Stat - Implicit - Summon Damage
Stat - Implicit - Max Agility Orbs
Stat - Implicit - Projectile Amount

[imbue Large]
Stat - Implicit - Minor Phys Damage
Stat - Implicit - Minor Plague Damage
Stat - Implicit - Minor Marksman Damage
Stat - Implicit - Major Marksman Damage

[imbue Small]
Stat - Implicit - Evasion
Stat - Implicit - Endurance
Stat - Implicit - Life %
Stat - Implicit - Hybrid Life Mana %
Stat - Implicit - Life Mana Hybrid
Stat - Implicit - Move Speed

[relics]
Split Shot - Plague Bullets - Unique Large Relic | основа билда: выстрел в чуму + рикошеты
Split Shot - Blunderbuss - Unique Grand Relic | заряженный выстрел
Summon the Guard - Stolen Weapons - Unique Grand Relic | стражи стреляют вашим выстрелом дробью
All Spell Skills - Headless Doll - Unique Large Relic | урон за каждого призванного
All Skills - Careful Hunter - Unique Small Relic
Passage - Ticket - Unique Small Relic | телепорт призванных
Replica Relic - Miracle Droplet - Miracles Unique Small Relic
Miracles - Manifested Miracle of Faith - Unique Relic

[relic affixes]
# особые (редкие) свойства
All Skills - Rare - Increase Damage vs Blighted and Withered Affix
All Skills - Rare - Increase Marksman Damage on Evade Affix
Splitshot - Rare - Increased Damage and ManaCost Affix
Stat - Rare - Projectile Amount Affix
All Bullet Skills - Rare - Close Damage Bonus Affix
All Marksman Skills - Rare - Evasion on Hit Affix
# основные
PlagueDamageBonusAffix
MajorPlagueDamageBonusAffix
PhysicalDamageBonusAffix
MajorPhysicalDamageBonusAffix
CriticalChanceMultiplierAffix
CriticalDamageMultiplierAffix
AttackSpeedAffix
BaseLifeAffix
Life Multiplier Affix

[relic useless]
# Формат: ID модификатора | пояснение. Физ. урон здесь НЕ указан: созвездие Ойсин — «Травничество»
# переносит все физ. бонусы в чуму (бонусы к физе = бонусы к чуме).

[corrupt]
Stat - Implicit - Max Resistances
Stat - Implicit - All Resist (Greater)
Stat - Implicit - All Resist (Major)
Stat - Implicit - All Resist (Minor)
Stat - Implicit - Life and Life Regen
Stat - Implicit - Healing Received
";
    }
}
