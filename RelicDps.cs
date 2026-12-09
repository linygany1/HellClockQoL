using System;
using System.Collections.Generic;
using HarmonyLib;
using HellClock.RelicInventory;
using UnityEngine;

namespace HellClockQoL
{
    /// <summary>DPS line for relic tooltips: gain if equipped, or current contribution if already equipped.</summary>
    internal static class RelicDps
    {
        public static readonly Dictionary<RelicTooltipInfo, string> Labels = new Dictionary<RelicTooltipInfo, string>();
        public static readonly Dictionary<RelicTooltipInfo, string> Tags = new Dictionary<RelicTooltipInfo, string>();

        // The tooltip is rebuilt often (key presses, hover); don't re-measure the same relic every time.
        private static RelicInventoryItem _lastRelic;
        private static string _lastText;
        private static float _lastTime;

        public static void Update(RelicTooltipInfo tooltip, RelicInventoryItem relic)
        {
            if (DpsEngine.Busy) return;
            Labels.Remove(tooltip);
            Tags.Remove(tooltip);
            if (relic != null && Plugin.BuildProfileEnabled.Value)
            {
                string tag = BuildProfile.RelicTag(relic);
                if (tag != null) Tags[tooltip] = tag;
            }
            if (!Plugin.RelicDpsEnabled.Value || relic == null) return;

            if (!ReferenceEquals(relic, _lastRelic) || Time.unscaledTime - _lastTime > 5f)
            {
                DpsEngine.LastProbe = "relic tooltip";
                double? gain = DpsEngine.RelicGainPercent(relic, out bool equipped, out bool partial);
                string note = equipped ? "вклад надетой" : "если надеть";
                if (partial) note += "; особые свойства не учтены";
                _lastText = gain == null
                    ? (partial ? "<color=#9a9a9a>DPS: особые свойства не оцениваются</color>" : null)
                    : BlessingDps.Format(gain.Value, note);
                _lastRelic = relic;
                _lastTime = Time.unscaledTime;
            }
            if (_lastText != null) Labels[tooltip] = _lastText;
        }
    }

    [HarmonyPatch(typeof(RelicTooltipInfo), nameof(RelicTooltipInfo.Setup))]
    internal static class RelicTooltipSetupPatch
    {
        private static void Postfix(RelicTooltipInfo __instance, RelicTooltipData data)
        {
            try { RelicDps.Update(__instance, data.Relic); }
            catch (Exception e) { Plugin.Log.LogWarning($"Relic DPS estimate failed: {e}"); }
        }
    }
}
