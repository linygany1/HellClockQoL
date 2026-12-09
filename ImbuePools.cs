using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using HellClock.Currency;
using HellClock.Extensions.HelperTypes;
using HellClock.RelicInventory;
using HellClock.RelicInventory.Affixes;
using HellClock.RelicInventory.Affixes.Special;
using K10.Localization;
using UnityEngine;

namespace HellClockQoL
{
    /// <summary>
    /// Lists the implicit affixes an imbue (Fury/Faith/Discipline) or corruption currency can put on a relic,
    /// with their chances and tier roll ranges, taken from the same pool the game rolls from.
    /// </summary>
    internal static class ImbuePools
    {
        public static RelicInventoryItem LastRelic;
        public static RelicTooltipInfo LastTooltip;
        public static CraftingToolSlot HoveredSlot;

        internal static CraftingWidget _widget; // set by a patch when a currency is picked up

        private static readonly FieldInfo ImbueCategoryField = AccessTools.Field(typeof(ImbueAffixCurrencyDefinition), "_implicitAffixCategory");
        private static readonly FieldInfo ImbueSharedField = AccessTools.Field(typeof(ImbueAffixCurrencyDefinition), "_sharedAffixSlot");
        private static readonly FieldInfo CorruptionOutcomesField = AccessTools.Field(typeof(CorruptionCurrencyDefinition), "_outcomeChances");
        private static readonly PropertyInfo EffectCategoryProp = AccessTools.Property(typeof(RelicAffixEffect), "EImplicitAffixCategory");
        private static readonly FieldInfo ImplicitDataField = AccessTools.Field(typeof(RelicInventoryItem), "_implicitAffixesData");

        private static readonly EImplicitAffixCategory[] ImbueCategories =
            { EImplicitAffixCategory.FuryImbued, EImplicitAffixCategory.FaithImbued, EImplicitAffixCategory.DisciplineImbued };

        /// <summary>The imbue/corruption currency the player is pointing at or holding, if any.</summary>
        public static CurrencyDefinition ActiveCurrency()
        {
            if (HoveredSlot != null && HoveredSlot.isActiveAndEnabled && IsPoolCurrency(HoveredSlot.CurrencyDefinition))
                return HoveredSlot.CurrencyDefinition;

            CraftingToolSlot held = _widget != null ? _widget.CurrentDraggedSlot : null;
            if (held != null && IsPoolCurrency(held.CurrencyDefinition)) return held.CurrencyDefinition;
            return null;
        }

        public static bool IsPoolCurrency(CurrencyDefinition c) => c is ImbueAffixCurrencyDefinition || c is CorruptionCurrencyDefinition;

        // ---------------- text ----------------

        private static readonly Dictionary<string, string> Cache = new Dictionary<string, string>();
        private static float _cacheTime;

        public static string TextFor(RelicInventoryItem relic, CurrencyDefinition currency)
        {
            if (relic == null || currency == null) return null;
            string key = $"{relic.GetHashCode()}|{((UnityEngine.Object)currency).GetInstanceID()}|{relic.Tier}|{relic.IsCorrupted}";
            if (Time.unscaledTime - _cacheTime > 4f) { Cache.Clear(); _cacheTime = Time.unscaledTime; }
            if (Cache.TryGetValue(key, out string cached)) return cached;
            string text;
            try { text = Build(relic, currency); }
            catch (Exception e) { Plugin.Log.LogWarning($"Imbue pool text failed: {e}"); text = null; }
            Cache[key] = text;
            return text;
        }

        /// <summary>All three imbue pools for a relic (one column each).</summary>
        public static List<string> AllImbueTexts(RelicInventoryItem relic)
        {
            var list = new List<string>();
            if (relic == null) return list;
            foreach (EImplicitAffixCategory cat in ImbueCategories)
            {
                string key = $"all|{relic.GetHashCode()}|{cat}|{relic.Tier}";
                if (Time.unscaledTime - _cacheTime > 4f) { Cache.Clear(); _cacheTime = Time.unscaledTime; }
                if (!Cache.TryGetValue(key, out string t))
                {
                    try
                    {
                        var sb = new StringBuilder();
                        sb.Append($"<b><color={CategoryColor(cat)}>{CategoryName(cat)}</color></b>\n");
                        AppendPool(sb, relic, cat, 1.0, SharedSlotsFor(cat));
                        t = sb.ToString().TrimEnd('\n');
                    }
                    catch (Exception e) { Plugin.Log.LogWarning($"Imbue pool text failed: {e}"); t = null; }
                    Cache[key] = t;
                }
                if (t != null) list.Add(t);
            }
            return list;
        }

        private static Dictionary<EImplicitAffixCategory, EImplicitAffixCategory[]> _shared;

        /// <summary>Which implicit categories an imbue of this category replaces (from the currency assets).</summary>
        private static EImplicitAffixCategory[] SharedSlotsFor(EImplicitAffixCategory cat)
        {
            if (_shared == null)
            {
                _shared = new Dictionary<EImplicitAffixCategory, EImplicitAffixCategory[]>();
                foreach (var c in Resources.FindObjectsOfTypeAll<ImbueAffixCurrencyDefinition>())
                {
                    var k = (EImplicitAffixCategory)ImbueCategoryField.GetValue(c);
                    if (!_shared.ContainsKey(k)) _shared[k] = ImbueSharedField.GetValue(c) as EImplicitAffixCategory[];
                }
            }
            return _shared.TryGetValue(cat, out var v) && v != null ? v : new[] { cat };
        }

        private static string Build(RelicInventoryItem relic, CurrencyDefinition currency)
        {
            var sb = new StringBuilder();
            string name = RosettaStone.Interpret(currency.NameLocalizationKey);
            sb.Append($"<b><color=#FFD36A>{name}</color></b>  <color=#B8B8B8>{RelicLine(relic)}</color>\n");

            if (currency is ImbueAffixCurrencyDefinition)
            {
                var cat = (EImplicitAffixCategory)ImbueCategoryField.GetValue(currency);
                var shared = ImbueSharedField.GetValue(currency) as EImplicitAffixCategory[];
                if (relic.IsCorrupted) sb.Append("<color=#FF6A6A>Реликвия осквернена — применить нельзя</color>\n");
                AppendReplaced(sb, relic, shared);
                AppendPool(sb, relic, cat, 1.0, shared);
            }
            else if (currency is CorruptionCurrencyDefinition)
            {
                if (relic.IsCorrupted) sb.Append("<color=#FF6A6A>Реликвия уже осквернена</color>\n");
                var outcomes = CorruptionOutcomesField.GetValue(currency) as WeightedList<ECorruptionOutcome>;
                double corruptShare = 1.0;
                if (outcomes != null)
                {
                    double sum = 0;
                    for (int i = 0; i < outcomes.Count; i++) sum += outcomes[i].Weight;
                    for (int i = 0; i < outcomes.Count; i++)
                    {
                        double p = sum > 0 ? outcomes[i].Weight / sum : 0;
                        if (outcomes[i].Value == ECorruptionOutcome.CorruptionImplicit) corruptShare = p;
                        sb.Append($"{OutcomeName(outcomes[i].Value)}  <color=#FFD36A>{p * 100:0.#}%</color>\n");
                    }
                }
                sb.Append($"\n<b>Модификатор порчи</b> <color=#B8B8B8>(шанс от общего числа применений)</color>\n");
                AppendReplaced(sb, relic, new[] { EImplicitAffixCategory.Corrupted });
                AppendPool(sb, relic, EImplicitAffixCategory.Corrupted, corruptShare, new[] { EImplicitAffixCategory.Corrupted });
            }
            return sb.ToString().TrimEnd('\n');
        }

        private static void AppendReplaced(StringBuilder sb, RelicInventoryItem relic, EImplicitAffixCategory[] shared)
        {
            if (shared == null || !(ImplicitDataField?.GetValue(relic) is List<ImplicitAffixData> current)) return;
            ERelicCategory relicCat = relic.RelicBaseDefinition.ERelicCategory;
            foreach (ImplicitAffixData d in current)
            {
                if (d == null || Array.IndexOf(shared, d.EImplicitAffixCategory) < 0) continue;
                var eff = new RelicAffixEffect(new object(), d.RelicAffixData, 0, relicCat, d.EImplicitAffixCategory);
                sb.Append($"<color=#FF9A6A>Заменит: {Describe(eff, false)}</color>\n");
            }
        }

        private static void AppendPool(StringBuilder sb, RelicInventoryItem relic, EImplicitAffixCategory cat, double scale, EImplicitAffixCategory[] shared)
        {
            var sizeConfig = relic.RelicBaseDefinition.RelicSizeConfig;
            if (sizeConfig == null || !sizeConfig.ImplicitAffixPool.TryGetValue(cat, out WeightedList<RelicAffixRef> pool) || pool == null || pool.Count == 0)
            {
                sb.Append("<color=#9a9a9a>нет модификаторов для этого размера</color>\n");
                return;
            }

            double sum = 0;
            for (int i = 0; i < pool.Count; i++) sum += pool[i].Weight;

            ERelicCategory relicCat = relic.RelicBaseDefinition.ERelicCategory;
            var chances = new List<double>();
            var texts = new List<string>();
            var probes = new List<RelicAffixEffect>();
            var wanted = new List<bool>();
            bool corruption = cat == EImplicitAffixCategory.Corrupted;
            ERelicSize size = relic.RelicBaseDefinition.ERelicSize;
            for (int i = 0; i < pool.Count; i++)
            {
                var w = pool[i];
                RelicAffixDefinition def = w.Value != null ? RelicAffixDefinition.GetFromID(w.Value.ReferenceHashID) : null;
                if (def == null) continue;
                string desc;
                RelicAffixEffect probe = null;
                try
                {
                    desc = Describe(new RelicAffixEffect(new object(), new RelicAffixData(def.HashID, 1f, relic.Tier), 0, relicCat, cat), true);
                    // DPS is measured at an average roll.
                    probe = new RelicAffixEffect(new object(), new RelicAffixData(def.HashID, 0.5f, relic.Tier), 0, relicCat, cat);
                }
                catch (Exception e)
                {
                    desc = ((UnityEngine.Object)def).name;
                    Plugin.Log.LogDebug($"Affix description failed for {desc}: {e.Message}");
                }
                chances.Add(sum > 0 ? w.Weight / sum * scale : 0);
                texts.Add(desc);
                probes.Add(probe);
                wanted.Add(Plugin.BuildProfileEnabled.Value && BuildProfile.WantedImplicit(((UnityEngine.Object)def).name, size, corruption));
            }

            double?[] gains = new double?[probes.Count];
            if (Plugin.RelicDpsEnabled.Value)
            {
                try
                {
                    var replaced = new List<RelicAffixEffect>();
                    if (shared != null && relic.AllAffixEffects != null)
                        foreach (var e in relic.AllAffixEffects)
                        {
                            var c = EffectCategoryProp?.GetValue(e, null) as EImplicitAffixCategory?;
                            if (c.HasValue && Array.IndexOf(shared, c.Value) >= 0) replaced.Add(e);
                        }
                    var valid = new List<RelicAffixEffect>();
                    var index = new List<int>();
                    for (int i = 0; i < probes.Count; i++) if (probes[i] != null) { valid.Add(probes[i]); index.Add(i); }
                    DpsEngine.LastProbe = $"imbue pool {cat}";
                    double?[] g = DpsEngine.AffixSwapGains(relic, replaced, valid);
                    for (int k = 0; k < g.Length; k++) gains[index[k]] = g[k];
                }
                catch (Exception e) { Plugin.Log.LogWarning($"Imbue DPS failed: {e}"); }
            }

            bool anyGain = gains.Any(g => g != null);
            var order = Enumerable.Range(0, texts.Count).ToList();
            order.Sort((a, b) =>
            {
                int c = anyGain ? (gains[b] ?? double.MinValue).CompareTo(gains[a] ?? double.MinValue) : 0;
                return c != 0 ? c : chances[b].CompareTo(chances[a]);
            });

            if (wanted.Contains(true))
            {
                double pw = 0;
                for (int i = 0; i < wanted.Count; i++) if (wanted[i]) pw += chances[i];
                sb.Append($"<color=#FFD36A>[билд] шанс выпадения: {pw * 100:0.#}%</color>\n");
            }

            if (anyGain)
            {
                double totalP = 0, expected = 0, pGood = 0;
                for (int i = 0; i < texts.Count; i++)
                {
                    if (gains[i] == null) continue;
                    totalP += chances[i];
                    expected += chances[i] * gains[i].Value;
                    if (gains[i].Value >= 1) pGood += chances[i];
                }
                if (totalP > 0)
                    sb.Append($"<color=#B8B8B8>в среднем {BlessingDpsSign(expected / totalP)} DPS · шанс ≥+1%: {pGood / totalP * scale * 100:0}%</color>\n");
            }

            foreach (int i in order)
            {
                string gain = gains[i] != null ? GainTag(gains[i].Value) + "  " : anyGain ? "<color=#9a9a9a>DPS ?</color>  " : "";
                string star = wanted[i] ? "<color=#FFD36A><b>[билд]</b></color> " : "";
                sb.Append($"{star}{gain}<color=#B8B8B8>шанс {chances[i] * 100:0.#}%</color>  {texts[i]}\n");
            }
        }

        private static string BlessingDpsSign(double g) => $"{g:+0.0;-0.0;0.0}%";

        private static string GainTag(double g)
        {
            if (Math.Abs(g) < 0.05) return "<color=#9a9a9a>DPS ±0</color>";
            string color = g > 0 ? "#7CFC6A" : "#FF6A6A";
            return $"<color={color}><b>{g:+0.0;-0.0}% DPS</b></color>";
        }

        /// <summary>Affix text as the tooltip shows it; with range=true, the value is the tier max and the range follows.</summary>
        private static string Describe(RelicAffixEffect eff, bool range)
        {
            bool isBehaviour = eff.RelicAffixDefinition is SkillBehaviorAffixDefinition;
            var option = range && isBehaviour ? EAffixDescriptionOption.ShowRollRange : (EAffixDescriptionOption)0;
            LocalizationDescription ld = eff.GetLocalizedDescription(option);
            string text = ld.UseInline ? ld.Description : RosettaStone.Interpret(ld.Description);
            text = Clean(text);
            if (range && !isBehaviour)
                text += $"  <color=#9a9a9a>[{Clean(RosettaStone.Interpret(eff.MinRollFormatted))} – {Clean(RosettaStone.Interpret(eff.MaxRollFormatted))}]</color>";
            return text;
        }

        private static readonly Regex StyleRx = new Regex("<style=\"?[^\">]*\"?>(.*?)(</style>|$)", RegexOptions.Singleline);
        private static readonly Regex TnfRx = new Regex(@"TNF:\(([^()]*(\([^()]*\))?[^()]*)\)");
        private static readonly Regex ColorQuoteRx = new Regex("<color=\"([^\"]*)\">");
        private static readonly Regex OtherTagRx = new Regex(@"</?(?!(?:b|i|color)\b)[a-zA-Z][^>]*>");
        private static readonly Regex SpacesRx = new Regex(@"\s{2,}");

        /// <summary>TextMeshPro markup to what IMGUI can render.</summary>
        internal static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Replace("\r", "").Replace("\n", " ").Replace("<br>", " ");
            text = TnfRx.Replace(text, "$1");
            text = StyleRx.Replace(text, "<color=#F2E2B0>$1</color>");
            text = ColorQuoteRx.Replace(text, "<color=$1>");
            text = OtherTagRx.Replace(text, "");
            return SpacesRx.Replace(text, " ").Trim();
        }

        private static string RelicLine(RelicInventoryItem relic)
        {
            string size = "";
            try { size = RosettaStone.Interpret(relic.RelicBaseDefinition.SizeNameLocalizationKey); } catch { }
            return $"{size}, тир {relic.Tier}".TrimStart(',', ' ');
        }

        private static string CategoryName(EImplicitAffixCategory c)
        {
            switch (c)
            {
                case EImplicitAffixCategory.FuryImbued: return "Ярость";
                case EImplicitAffixCategory.FaithImbued: return "Вера";
                case EImplicitAffixCategory.DisciplineImbued: return "Дисциплина";
                default: return "Порча";
            }
        }

        private static string CategoryColor(EImplicitAffixCategory c)
        {
            switch (c)
            {
                case EImplicitAffixCategory.FuryImbued: return "#FF6A6A";
                case EImplicitAffixCategory.FaithImbued: return "#6AB8FF";
                case EImplicitAffixCategory.DisciplineImbued: return "#7CFC6A";
                default: return "#C07CFF";
            }
        }

        private static string OutcomeName(ECorruptionOutcome o)
        {
            switch (o)
            {
                case ECorruptionOutcome.Nothing: return "Ничего не меняется";
                case ECorruptionOutcome.RedrawAffixes: return "Переброс модификаторов";
                case ECorruptionOutcome.CorruptionImplicit: return "Модификатор порчи";
                case ECorruptionOutcome.IncreaseAffixRolls: return "Улучшение роллов";
                default: return o.ToString();
            }
        }
    }

    [HarmonyPatch(typeof(RelicTooltipInfo), nameof(RelicTooltipInfo.Setup))]
    internal static class ImbueRelicTooltipPatch
    {
        private static void Postfix(RelicTooltipInfo __instance, RelicTooltipData data)
        {
            if (data.Relic == null) return;
            ImbuePools.LastRelic = data.Relic;
            ImbuePools.LastTooltip = __instance;
        }
    }

    [HarmonyPatch(typeof(CraftingWidget), nameof(CraftingWidget.CreateClonedSlot))]
    internal static class CraftingWidgetClonePatch
    {
        private static void Postfix(CraftingWidget __instance) => ImbuePools._widget = __instance;
    }

    [HarmonyPatch(typeof(CraftingToolSlot), nameof(CraftingToolSlot.OnPointerEnter))]
    internal static class CraftingSlotEnterPatch
    {
        private static void Postfix(CraftingToolSlot __instance) => ImbuePools.HoveredSlot = __instance;
    }

    [HarmonyPatch(typeof(CraftingToolSlot), nameof(CraftingToolSlot.OnPointerExit))]
    internal static class CraftingSlotExitPatch
    {
        private static void Postfix(CraftingToolSlot __instance)
        {
            if (ImbuePools.HoveredSlot == __instance) ImbuePools.HoveredSlot = null;
        }
    }
}
