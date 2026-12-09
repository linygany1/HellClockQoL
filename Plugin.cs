using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace HellClockQoL
{
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "local.hellclock.qol";
        public const string Name = "Hell Clock QoL";
        public const string Version = "0.8.0";

        internal static ManualLogSource Log;

        // DPS meter
        internal static ConfigEntry<bool> DpsMeterEnabled;
        internal static ConfigEntry<KeyCode> DpsMeterToggleKey;
        internal static ConfigEntry<KeyCode> DpsMeterResetKey;
        internal static ConfigEntry<float> DpsWindowSeconds;
        internal static ConfigEntry<int> DpsTopSkills;
        internal static ConfigEntry<Vector2> DpsMeterPosition;

        // Chest markers
        internal static ConfigEntry<bool> ChestMarkersEnabled;
        internal static ConfigEntry<KeyCode> ChestMarkersToggleKey;
        internal static ConfigEntry<float> ChestMaxDistance;

        // Relic rolls
        internal static ConfigEntry<bool> AlwaysShowRollRanges;
        internal static ConfigEntry<bool> ShowRollQuality;
        internal static ConfigEntry<bool> ImbuePoolsEnabled;
        internal static ConfigEntry<bool> ImbueShowAll;
        internal static ConfigEntry<KeyCode> ImbueShowAllKey;

        // Blessing DPS gain
        internal static ConfigEntry<bool> BlessingDpsEnabled;
        internal static ConfigEntry<bool> RelicDpsEnabled;
        internal static ConfigEntry<bool> BuildProfileEnabled;
        internal static ConfigEntry<string> MaxrollUrl;
        internal static ConfigEntry<KeyCode> BuildImportKey;

        private void Awake()
        {
            Log = Logger;

            DpsMeterEnabled = Config.Bind("DpsMeter", "Enabled", true, "Show the DPS meter.");
            DpsMeterToggleKey = Config.Bind("DpsMeter", "ToggleKey", KeyCode.F8, "Show/hide the DPS meter.");
            DpsMeterResetKey = Config.Bind("DpsMeter", "ResetKey", KeyCode.F9, "Reset the DPS meter (it also resets at the start of each run).");
            DpsWindowSeconds = Config.Bind("DpsMeter", "WindowSeconds", 5f, "Window for the 'current DPS' value, in seconds.");
            DpsTopSkills = Config.Bind("DpsMeter", "TopSkills", 6, "How many skills to list.");
            DpsMeterPosition = Config.Bind("DpsMeter", "Position", new Vector2(20f, 260f), "Top-left corner of the meter, in screen pixels.");

            ChestMarkersEnabled = Config.Bind("ChestMarkers", "Enabled", true, "Show markers/edge arrows for unopened chests.");
            ChestMarkersToggleKey = Config.Bind("ChestMarkers", "ToggleKey", KeyCode.F7, "Show/hide chest markers.");
            ChestMaxDistance = Config.Bind("ChestMarkers", "MaxDistance", 0f, "Hide chests farther than this (meters). 0 = no limit.");

            AlwaysShowRollRanges = Config.Bind("Relics", "AlwaysShowRollRanges", true, "Always show the tier roll range on relic/gear affixes (no need to hold the Roll Info key).");
            ShowRollQuality = Config.Bind("Relics", "ShowRollQuality", true, "Append the roll quality (0-100% of the range) to each relic affix.");

            ImbuePoolsEnabled = Config.Bind("Relics", "ShowImbuePools", true, "When an imbue/corruption currency is hovered or held, list every modifier it can add to the relic (chance and tier range).");
            ImbueShowAll = Config.Bind("Relics", "ShowAllImbuePools", false, "Always show the Fury/Faith/Discipline pools next to relic tooltips.");
            ImbueShowAllKey = Config.Bind("Relics", "ShowAllImbuePoolsKey", KeyCode.F6, "Toggle ShowAllImbuePools.");

            BlessingDpsEnabled = Config.Bind("Blessings", "ShowDpsGain", true, "Show the estimated DPS change over blessing cards (stat, skill and relic blessings).");
            RelicDpsEnabled = Config.Bind("Relics", "ShowDpsGain", true, "Show the estimated DPS change above relic tooltips.");

            BuildProfileEnabled = Config.Bind("Build", "Enabled", true, "Mark blessings (priority / banish / avoid) and imbue modifiers from BepInEx/config/HellClockQoL.build.txt.");
            MaxrollUrl = Config.Bind("Build", "MaxrollUrl", "", "Link to a maxroll.gg Hell Clock planner (https://maxroll.gg/hell-clock/planner/<id>). When it differs from the imported one, the build profile is rebuilt from it at startup.");
            BuildImportKey = Config.Bind("Build", "ImportFromClipboardKey", KeyCode.F10, "Copy a maxroll planner link, press this key in game: the build profile is rebuilt from that planner.");
            if (BuildProfileEnabled.Value) BuildProfile.Load();

            var host = new GameObject("HellClockQoL.Host");
            host.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(host);
            host.AddComponent<Overlay>();

            new Harmony(Guid).PatchAll(typeof(Plugin).Assembly);
            Log.LogInfo($"{Name} {Version} loaded.");
        }
    }
}
