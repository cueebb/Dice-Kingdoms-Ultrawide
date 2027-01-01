using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using UnityEngine;

namespace DiceKingdomsUltrawide
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public sealed class Plugin : BasePlugin
    {
        public const string PluginGuid = "com.community.dicekingdoms.ultrawide";
        public const string PluginName = "Dice Kingdoms Ultrawide";
        public const string PluginVersion = "1.2.0";

        internal static ManualLogSource LoggerInstance { get; private set; } = null!;
        internal static Plugin Instance { get; private set; } = null!;

        // General & Runtime Settings
        internal ConfigEntry<bool> Enabled { get; private set; } = null!;
        internal ConfigEntry<string> ToggleHotkey { get; private set; } = null!;
        internal ConfigEntry<string> DumpUiHotkey { get; private set; } = null!;
        internal ConfigEntry<float> ReapplyIntervalSeconds { get; private set; } = null!;
        internal ConfigEntry<bool> DebugLogging { get; private set; } = null!;

        // Display & Resolution Settings
        internal ConfigEntry<bool> ForceNativeResolution { get; private set; } = null!;
        internal ConfigEntry<int> TargetWidth { get; private set; } = null!;
        internal ConfigEntry<int> TargetHeight { get; private set; } = null!;
        internal ConfigEntry<string> FullScreenModeSetting { get; private set; } = null!;
        internal ConfigEntry<bool> InjectResolutionEntries { get; private set; } = null!;
        internal ConfigEntry<bool> UnlockRefreshRate { get; private set; } = null!;

        // Camera & FOV Settings
        internal ConfigEntry<string> FovMode { get; private set; } = null!;
        internal ConfigEntry<float> BaseVerticalFov { get; private set; } = null!;
        internal ConfigEntry<float> FovMultiplier { get; private set; } = null!;
        internal ConfigEntry<bool> AdjustOrthographicSize { get; private set; } = null!;
        internal ConfigEntry<bool> RemoveCameraBlackBars { get; private set; } = null!;

        // UI & CanvasScaler Settings
        internal ConfigEntry<string> CanvasMatchMode { get; private set; } = null!;
        internal ConfigEntry<float> MatchWidthOrHeight { get; private set; } = null!;
        internal ConfigEntry<int> ReferenceWidth { get; private set; } = null!;
        internal ConfigEntry<int> ReferenceHeight { get; private set; } = null!;
        internal ConfigEntry<bool> ConstrainHudTo16x9 { get; private set; } = null!;
        internal ConfigEntry<string> SafeZoneKeywords { get; private set; } = null!;
        internal ConfigEntry<string> FullBleedExclusions { get; private set; } = null!;
        internal ConfigEntry<string> BottomLeftFixMode { get; private set; } = null!;
        internal ConfigEntry<string> BottomLeftKeywords { get; private set; } = null!;
        internal ConfigEntry<float> BottomLeftOffsetThreshold { get; private set; } = null!;
        internal ConfigEntry<bool> RightCenterCustomGameMenu { get; private set; } = null!;
        internal ConfigEntry<string> RightCenterKeywords { get; private set; } = null!;
        internal ConfigEntry<float> RightCenterEdgePadding { get; private set; } = null!;
        internal ConfigEntry<bool> OverrideAspectRatioFitters { get; private set; } = null!;

        private Harmony? _harmony;
        private GameObject? _controllerObject;

        public override void Load()
        {
            Instance = this;
            LoggerInstance = Log;

            BindConfiguration();

            LoggerInstance.LogInfo($"Loading {PluginName} v{PluginVersion} (IL2CPP)...");

            // Register custom MonoBehaviour into IL2CPP domain
            ClassInjector.RegisterTypeInIl2Cpp<UltrawideController>();

            // Create persistent controller host
            _controllerObject = new GameObject($"{PluginGuid}.Controller");
            _controllerObject.hideFlags = HideFlags.HideAndDontSave;
            UnityEngine.Object.DontDestroyOnLoad(_controllerObject);
            _controllerObject.AddComponent<UltrawideController>();

            // Apply HarmonyX patches for Screen, Camera, and CanvasScaler
            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll();

            LoggerInstance.LogInfo(
                $"Loaded successfully. Target: {TargetWidth.Value}x{TargetHeight.Value} | Mode: {CanvasMatchMode.Value} | Toggle: {ToggleHotkey.Value}"
            );
        }

        private void BindConfiguration()
        {
            Enabled = Config.Bind(
                "01. General",
                "Enabled",
                true,
                "Master switch for ultrawide fixes. Can be toggled live using ToggleHotkey."
            );

            ToggleHotkey = Config.Bind(
                "01. General",
                "ToggleHotkey",
                "F10",
                "Unity KeyCode to toggle ultrawide adjustments on/off in real time (F9, F10, F11, F12, or None)."
            );

            DumpUiHotkey = Config.Bind(
                "01. General",
                "DumpUiHotkey",
                "F8",
                "Unity KeyCode to log active Canvas children and bottom-anchored UI RectTransforms to BepInEx/LogOutput.log (or None)."
            );

            ReapplyIntervalSeconds = Config.Bind(
                "01. General",
                "ReapplyIntervalSeconds",
                2.0f,
                "Periodic interval (in seconds) to verify newly spawned canvases and cameras."
            );

            DebugLogging = Config.Bind(
                "01. General",
                "DebugLogging",
                true,
                "Log detected CanvasScalers, Cameras, and resolution changes to BepInEx/LogOutput.log."
            );

            ForceNativeResolution = Config.Bind(
                "02. Display",
                "ForceNativeResolution",
                true,
                "Force the configured ultrawide resolution on startup and override locked 16:9 SetResolution calls."
            );

            TargetWidth = Config.Bind(
                "02. Display",
                "TargetWidth",
                3440,
                "Desired horizontal resolution in pixels (e.g. 2560, 3440, 3840, 5120)."
            );

            TargetHeight = Config.Bind(
                "02. Display",
                "TargetHeight",
                1440,
                "Desired vertical resolution in pixels (e.g. 1080, 1440, 1600, 2160)."
            );

            FullScreenModeSetting = Config.Bind(
                "02. Display",
                "FullScreenMode",
                "FullScreenWindow",
                "Unity FullScreenMode: FullScreenWindow, ExclusiveFullScreen, or Windowed."
            );

            InjectResolutionEntries = Config.Bind(
                "02. Display",
                "InjectResolutionEntries",
                true,
                "Ensure common 21:9, 24:10, and 32:9 resolutions are appended to Screen.resolutions."
            );

            UnlockRefreshRate = Config.Bind(
                "02. Display",
                "UnlockRefreshRate",
                true,
                "Preserve the monitor's current refresh rate instead of capping at 60 Hz."
            );

            FovMode = Config.Bind(
                "03. Camera",
                "FovMode",
                "hor_plus",
                "Camera FOV scaling mode: hor_plus, fixed_vertical, or custom_multiplier."
            );

            BaseVerticalFov = Config.Bind(
                "03. Camera",
                "BaseVerticalFov",
                58.0f,
                "Reference 16:9 vertical field of view in degrees."
            );

            FovMultiplier = Config.Bind(
                "03. Camera",
                "FovMultiplier",
                1.00f,
                "Used only when FovMode is set to custom_multiplier."
            );

            AdjustOrthographicSize = Config.Bind(
                "03. Camera",
                "AdjustOrthographicSize",
                true,
                "Maintain consistent vertical world framing for orthographic strategy/menu cameras."
            );

            RemoveCameraBlackBars = Config.Bind(
                "03. Camera",
                "RemoveCameraBlackBars",
                true,
                "Expand pillarboxed/letterboxed Camera.rect viewports to full (0, 0, 1, 1)."
            );

            CanvasMatchMode = Config.Bind(
                "04. UI",
                "CanvasMatchMode",
                "expand",
                "CanvasScaler mode: expand, match_height, match_width, or match_weighted."
            );

            MatchWidthOrHeight = Config.Bind(
                "04. UI",
                "MatchWidthOrHeight",
                1.00f,
                "Blend between matching width (0.0) and matching height (1.0) when using match_weighted."
            );

            ReferenceWidth = Config.Bind(
                "04. UI",
                "ReferenceWidth",
                1920,
                "Baseline UI reference width (usually 1920)."
            );

            ReferenceHeight = Config.Bind(
                "04. UI",
                "ReferenceHeight",
                1080,
                "Baseline UI reference height (usually 1080)."
            );

            ConstrainHudTo16x9 = Config.Bind(
                "04. UI",
                "ConstrainHudTo16x9",
                true,
                "Constrain stretch-fill HUD containers directly under root Canvases to a centered 16:9 safe zone."
            );

            SafeZoneKeywords = Config.Bind(
                "04. UI",
                "SafeZoneKeywords",
                "hud,safezone,ui,ingame,gameui,gameplay,topbar,bottombar,overlay,interface,mainpanel,content",
                "Comma-separated lowercase keywords for full-stretch root HUD containers to clamp to 16:9."
            );

            FullBleedExclusions = Config.Bind(
                "04. UI",
                "FullBleedExclusions",
                "background,backdrop,fade,blocker,dimmer,vignette,blur,transition,splash,loading,cursor,modalbg,sky",
                "Comma-separated lowercase keywords for full-screen layers that must remain edge-to-edge."
            );

            BottomLeftFixMode = Config.Bind(
                "04. UI",
                "BottomLeftFixMode",
                "safezone_16x9",
                "How to fix bottom-left anchored menus (e.g. Level 1/2/3 building lists, keyhints): safezone_16x9 (shift inward by 16:9 margin, preserves animations & sibling layout), force_center (pin directly to bottom-center), or off."
            );

            BottomLeftKeywords = Config.Bind(
                "04. UI",
                "BottomLeftKeywords",
                "build,building,level,lvl,tier,construct,hint,keyhint,key,rotate,control,prompt,hotkey,shortcut,legend,toolbar,action,tooltip,deck,slot",
                "Comma-separated lowercase keywords matching bottom-left menus (building lists, keyhints, rotate prompts, etc.)."
            );

            BottomLeftOffsetThreshold = Config.Bind(
                "04. UI",
                "BottomLeftOffsetThreshold",
                120.0f,
                "Also shift any bottom-left anchored panel inside an unconstrained full-width canvas if its original anchoredPosition.x is at least this many canvas units."
            );

            RightCenterCustomGameMenu = Config.Bind(
                "04. UI",
                "RightCenterCustomGameMenu",
                true,
                "Anchor the custom game / lobby settings menu to the middle-right screen edge on ultrawide displays so it does not cover player slots."
            );

            RightCenterKeywords = Config.Bind(
                "04. UI",
                "RightCenterKeywords",
                "customgame,custom_game,custom game,gamesettings,game_settings,game settings,lobbysettings,lobby_settings,matchsettings,match_settings,worldsettings,world_settings,roomsettings,room_settings,createlobby,create_lobby,creategame,create_game,create game,skirmishsettings,setuppanel,gamesetup,game_setup,ruleset,difficulty_panel",
                "Comma-separated lowercase keywords matching custom game / match settings panels to anchor to the right-center border."
            );

            RightCenterEdgePadding = Config.Bind(
                "04. UI",
                "RightCenterEdgePadding",
                24.0f,
                "Horizontal gap (in canvas units) between a right-centered menu and the right screen border."
            );

            OverrideAspectRatioFitters = Config.Bind(
                "04. UI",
                "OverrideAspectRatioFitters",
                true,
                "Relax restrictive AspectRatioFitter components locking backgrounds to 16:9."
            );
        }

        public override bool Unload()
        {
            _harmony?.UnpatchSelf();
            if (_controllerObject != null)
            {
                UnityEngine.Object.Destroy(_controllerObject);
                _controllerObject = null;
            }
            return base.Unload();
        }
    }
}
