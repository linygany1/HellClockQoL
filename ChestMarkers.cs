using System.Collections.Generic;
using HarmonyLib;
using HellClock.Chests;

namespace HellClockQoL
{
    /// <summary>Tracks chests that were spawned on the current floor and are not opened yet.</summary>
    internal static class ChestMarkers
    {
        public static readonly HashSet<ChestInteractable> Unopened = new HashSet<ChestInteractable>();

        public static void Cleanup() => Unopened.RemoveWhere(c => c == null);
    }

    [HarmonyPatch(typeof(ChestInteractable), nameof(ChestInteractable.Setup))]
    internal static class ChestSetupPatch
    {
        private static void Postfix(ChestInteractable __instance) => ChestMarkers.Unopened.Add(__instance);
    }

    [HarmonyPatch(typeof(ChestInteractable), nameof(ChestInteractable.ExecuteInteraction))]
    internal static class ChestOpenPatch
    {
        private static void Postfix(ChestInteractable __instance) => ChestMarkers.Unopened.Remove(__instance);
    }
}
