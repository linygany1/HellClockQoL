using System;
using HarmonyLib;
using HellClock.Gear;
using HellClock.RelicInventory;
using HellClock.RelicInventory.Affixes;
using K10.Localization;
using TMPro;
using UnityEngine;

namespace HellClockQoL
{
    /// <summary>
    /// Relic affixes: the game only shows "Tier N: min - max" while the Roll Info key is held.
    /// Show it always, and add how good the roll is within that range.
    /// </summary>
    [HarmonyPatch(typeof(RelicTooltipAffix), nameof(RelicTooltipAffix.SetRollInfoState))]
    internal static class RelicRollInfoAlwaysOn
    {
        private static void Prefix(ref bool state)
        {
            if (Plugin.AlwaysShowRollRanges.Value) state = true;
        }
    }

    [HarmonyPatch(typeof(GearTooltipInfo), nameof(GearTooltipInfo.SetRollInfoEnabled))]
    internal static class GearRollInfoAlwaysOn
    {
        private static void Prefix(ref bool value)
        {
            if (Plugin.AlwaysShowRollRanges.Value) value = true;
        }
    }

    [HarmonyPatch(typeof(RelicTooltipAffix), nameof(RelicTooltipAffix.Setup))]
    internal static class RelicRollQuality
    {
        private static readonly AccessTools.FieldRef<RelicTooltipAffix, TextMeshProUGUI> RollInfo =
            AccessTools.FieldRefAccess<RelicTooltipAffix, TextMeshProUGUI>("_rollInfo");

        private static void Postfix(RelicTooltipAffix __instance, RelicAffixEffect affixEffect)
        {
            try
            {
                TextMeshProUGUI label = RollInfo(__instance);
                if (label == null || affixEffect == null) return;

                if (Plugin.AlwaysShowRollRanges.Value)
                    label.gameObject.SetActive(true);
                if (!Plugin.ShowRollQuality.Value) return;

                string baseText = RosettaStone.Interpret(affixEffect.RollInfoFormatted);
                if (string.IsNullOrEmpty(baseText)) return;

                // The game drives this label through a localizer component; take it over.
                if (label.TryGetComponent<TextMeshLocalizer>(out var localizer))
                {
                    localizer.enabled = false;
                    UnityEngine.Object.Destroy(localizer);
                }

                float roll = Mathf.Clamp01(affixEffect.RelicAffixData.RollValue);
                int pct = Mathf.RoundToInt(roll * 100f);
                string color = pct >= 90 ? "#7CFC6A" : pct >= 70 ? "#E8D36A" : pct >= 40 ? "#D0D0D0" : "#FF8A6A";
                label.text = $"{baseText}  <color={color}>[{pct}%]</color>";
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Roll quality failed: {e}");
            }
        }
    }
}
