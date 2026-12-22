using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NOMADD.WSO
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.nomadd.wso";
        public const string PluginName = "NOMADD WSO";
        public const string PluginVersion = "0.2.6";

        public static Plugin Instance { get; private set; }
        public static ManualLogSource Log { get; private set; }

        public static ConfigEntry<KeyCode> ToggleMenuKey;
        public static ConfigEntry<bool> MasterEnabled;
        public static ConfigEntry<bool> VoiceEnabled;
        public static ConfigEntry<bool> HudTextEnabled;
        public static ConfigEntry<bool> TxEnabled;
        public static ConfigEntry<bool> ChatRxEnabled;
        public static ConfigEntry<bool> SurvivalEnabled;
        public static ConfigEntry<bool> RwrEnabled;
        public static ConfigEntry<bool> PictureEnabled;
        public static ConfigEntry<bool> SystemsEnabled;
        public static ConfigEntry<bool> SortieChatEnabled;
        public static ConfigEntry<bool> ApSyncEnabled;
        public static ConfigEntry<int> TtsSpeed;
        public static ConfigEntry<int> TtsVolume;
        public static ConfigEntry<VoiceOverlapMode> OverlapMode;
        public static ConfigEntry<string> PinnedAirfieldId;
        public static ConfigEntry<int> PictureRangeUnits;

        private Harmony _harmony;

        public WsoSettings Settings { get; private set; }
        public AirfieldAnchorService Anchors { get; private set; }
        public WsoVoiceEngine Voice { get; private set; }
        public WsoCommsProtocol Comms { get; private set; }
        public WsoThreatMonitor Monitor { get; private set; }
        public MapWsoUI MapUI { get; private set; }
        public AudioSettingsSyncUI AudioSync { get; private set; }

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            BindConfig();

            GameObject host = new GameObject("NOMADD_WSO_Host");
            DontDestroyOnLoad(host);
            host.hideFlags = HideFlags.HideAndDontSave;

            Settings = host.AddComponent<WsoSettings>();
            Anchors = host.AddComponent<AirfieldAnchorService>();
            Voice = host.AddComponent<WsoVoiceEngine>();
            Comms = host.AddComponent<WsoCommsProtocol>();
            Monitor = host.AddComponent<WsoThreatMonitor>();
            MapUI = host.AddComponent<MapWsoUI>();
            AudioSync = host.AddComponent<AudioSettingsSyncUI>();

            Settings.Initialize();
            Anchors.Initialize();
            Voice.Initialize(Settings);
            Comms.Initialize(Settings, Anchors, Voice);
            Monitor.Initialize(Settings, Anchors, Voice, Comms);
            MapUI.Initialize(Settings, Anchors, Voice);
            AudioSync.Initialize(Settings, Voice);

            _harmony = new Harmony(PluginGuid);
            try
            {
                WsoPatches.Apply(_harmony);
            }
            catch (Exception ex)
            {
                Log.LogError($"Harmony apply failed: {ex.Message}");
            }

            int patchedCount = 0;
            foreach (var _ in _harmony.GetPatchedMethods())
            {
                patchedCount++;
            }

            Log.LogInfo($"{PluginName} v{PluginVersion} initialized ({patchedCount} Harmony patches active).");
        }

        private void BindConfig()
        {
            ToggleMenuKey = Config.Bind("Debug", "ToggleMenuKey", KeyCode.F9,
                "Debug hotkey to toggle the WSO MFD screen while the map is maximized.");

            MasterEnabled = Config.Bind("General", "MasterEnabled", true,
                "Master enable for NOMADD WSO.");
            VoiceEnabled = Config.Bind("General", "VoiceEnabled", true,
                "Enable spoken WSO TTS callouts.");
            HudTextEnabled = Config.Bind("General", "HudTextEnabled", true,
                "Mirror concise WSO alerts onto the aircraft HUD report bar.");
            TxEnabled = Config.Bind("Comms", "TxEnabled", true,
                "Transmit compact [WSO1] allied team chat reports.");
            ChatRxEnabled = Config.Bind("Comms", "ChatRxEnabled", true,
                "Decode and localize incoming [WSO1] allied team chat reports.");

            SurvivalEnabled = Config.Bind("Categories", "SurvivalEnabled", true,
                "Enable P1 survival warnings (missiles, laser, nuke, pull-up, sink rate, traffic).");
            RwrEnabled = Config.Bind("Categories", "RwrEnabled", true,
                "Enable RWR and EW callouts (spikes, lock break, jammer dry, radar jammed).");
            PictureEnabled = Config.Bind("Categories", "PictureEnabled", true,
                "Enable air, SAM, cruise/ballistic, and naval picture callouts.");
            SystemsEnabled = Config.Bind("Categories", "SystemsEnabled", true,
                "Enable flares, Winchester, Bingo fuel, subsystem damage, and gear callouts.");

            SortieChatEnabled = Config.Bind("Extras", "SortieChatEnabled", true,
                "Allow Bingo/Winchester/On-Station team chat reports (opt-in extra, ON by default).");
            ApSyncEnabled = Config.Bind("Extras", "ApSyncEnabled", true,
                "Soft-hook NOMADD.Autopilot state changes when installed (ON by default).");

            TtsSpeed = Config.Bind("Voice", "TtsSpeed", 1,
                new ConfigDescription("WSO TTS rate (-10 to 10).", new AcceptableValueRange<int>(-10, 10)));
            TtsVolume = Config.Bind("Voice", "TtsVolume", 80,
                new ConfigDescription("WSO TTS volume (0 to 100).", new AcceptableValueRange<int>(0, 100)));
            OverlapMode = Config.Bind("Voice", "OverlapMode", VoiceOverlapMode.PriorityOwnCockpit,
                "PriorityOwnCockpit preempts overlapping chat TTS; Simultaneous allows concurrent speech.");
            PinnedAirfieldId = Config.Bind("Anchors", "PinnedAirfieldId", "",
                "Empty for auto nearest airfield; otherwise deterministic AF:XX ID.");
            PictureRangeUnits = Config.Bind("Picture", "PictureRangeUnits", 40,
                new ConfigDescription("Picture callout max range in player units (nm or km), steps of 5. 0 = ALL.", new AcceptableValueRange<int>(0, 80)));
        }

        private void Update()
        {
            WsoPatches.PollNativeKeybinds();
        }

        private void OnDestroy()
        {
            _harmony?.UnpatchSelf();
        }
    }
}
