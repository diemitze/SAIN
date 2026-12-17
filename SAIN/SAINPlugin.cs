global using EFTMath = MyExtensions;
using BepInEx;
using BepInEx.Configuration;
using SAIN.Components.BotController;
using SAIN.Editor;
using SAIN.Helpers;
using SAIN.Plugin;
using SAIN.Preset;
using SAIN.Preset.Server;
using SAIN.Preset.Shared;
using SAIN.Preset.Shared.Enums;
using SAIN.Preset.Shared.GlobalSettings.Categories.General;
using SPT.Reflection.Patching;
using UnityEngine;
using static SAIN.AssemblyInfoClass;

namespace SAIN;

[BepInPlugin(SAINGUID, SAINName, SAINVersionInfo.SAINVersion)]
[BepInDependency(BigBrainGUID, BigBrainVersion)]
//[BepInDependency(SPTGUID, SPTVersion)]
[BepInProcess(EscapeFromTarkov)]
[BepInIncompatibility("com.dvize.BushNoESP")]
[BepInIncompatibility("com.dvize.NoGrenadeESP")]
public class SAINPlugin : BaseUnityPlugin
{
    private PatchManager _patchManager;

    public static DebugSettings DebugSettings
    {
        get { return LoadedPreset.GlobalSettings.General.Debug; }
    }

    public static bool DebugMode
    {
        get { return DebugSettings.Logs.GlobalDebugMode; }
    }

    public static bool ProfilingMode
    {
        get { return DebugSettings.Logs.GlobalProfilingToggle; }
    }

    public static bool DrawDebugGizmos
    {
        get { return DebugSettings.Gizmos.DrawDebugGizmos; }
    }

    public static PresetEditorDefaults EditorDefaults
    {
        get { return PresetHandler.EditorDefaults; }
    }

    public static ECombatDecision ForceSoloDecision = ECombatDecision.None;

    public static ESquadDecision ForceSquadDecision = ESquadDecision.None;

    public static ESelfActionType ForceSelfDecision = ESelfActionType.None;

    public void Awake()
    {
        _patchManager = new(this, true);

        if (!PresetHandler.Init() || !EFTCoreSettings.Load())
        {
            Logger.LogError(
                "[SAIN] Startup aborted: could not load the presets and core overrides from the SAIN server mod, re-install SAIN correctly and restart."
            );

            return;
        }
        BotSpawnController.LoadExclusionList();
        BindConfigs();
        _patchManager.EnablePatches();
        BigBrainHandler.Init();
    }

    private void BindConfigs()
    {
        string category = "SAIN Editor";
        OpenEditorButton = Config.Bind(category, "Open Editor", false, "Opens the Editor on press");
        OpenEditorConfigEntry = Config.Bind(
            category,
            "Open Editor Shortcut",
            new KeyboardShortcut(KeyCode.F6),
            "The keyboard shortcut that toggles editor"
        );

        // Client-side so the SAIN server mod and its presets don't need changing.
        const string mounted = "Mounted Guns";
        StationaryEnabled = Config.Bind(mounted, "Bots Use Mounted Guns", true, "Bots near a mounted gun man it when their target is in its arc");
        StationaryForceCanUse = Config.Bind(
            mounted,
            "Allow For All Bot Types",
            true,
            "Many bot difficulty files disable mounted gun use. This overrides that"
        );
        StationaryMaxSearchDistance = Config.Bind(
            mounted,
            "Max Distance To Gun",
            50f,
            new ConfigDescription("How far a bot will travel to reach a mounted gun", new AcceptableValueRange<float>(10f, 150f))
        );
        StationaryMinEnemyDistance = Config.Bind(
            mounted,
            "Min Target Distance",
            30f,
            new ConfigDescription("Bots don't bother with a mounted gun for closer fights", new AcceptableValueRange<float>(5f, 200f))
        );
        StationaryLingerTime = Config.Bind(
            mounted,
            "Stay On Gun After Losing Sight",
            20f,
            new ConfigDescription("Seconds a bot keeps the gun trained on where you were", new AcceptableValueRange<float>(0f, 60f))
        );

        PmcVoiceLines = Config.Bind(
            "Voice",
            "PMC Voice Lines",
            PmcVoiceLevel.Reduced,
            "How much PMC bots talk: callouts, taunts, replies and idle mumbles. Full = SAIN default. Reduced = about 30 percent of them. Off = none. Pain, death and breathing are never touched. Does not affect other bot types"
        );

        PersonalityVoiceEnabled = Config.Bind(
            "Voice",
            "Personality Voice Lines",
            true,
            "Bots add voice lines that fit their personality, such as chads joking with friendly fire lines or timmys yelping while holding an angle. Goes through the normal talk limits and the PMC Voice Lines option"
        );

        const string perf = "Performance";
        LiteScavsEnabled = Config.Bind(
            perf,
            "Lighter Scav AI",
            true,
            "AI scavs (not player scavs) think less often about other bots, search cover slower, skip cover in AI fights far from you, and never flank. Fights against you are unchanged. PMCs, bosses and other bots are never affected"
        );
        LiteScavs.Enabled = LiteScavsEnabled.Value;
        LiteScavsEnabled.SettingChanged += (_, _) => LiteScavs.Enabled = LiteScavsEnabled.Value;

        SkipIdleLooks = Config.Bind(
            perf,
            "Skip Idle Sight Checks",
            true,
            "EFT's sight check for an enemy a bot has no line of sight to and no sight built up on changes nothing, so it is skipped. No behaviour change, the option is only here to compare"
        );
        SainProfiler.SkipIdleLooks = SkipIdleLooks.Value;
        SkipIdleLooks.SettingChanged += (_, _) => SainProfiler.SkipIdleLooks = SkipIdleLooks.Value;

        ProfilerEnabled = Config.Bind(
            perf,
            "Log Performance Breakdown",
            false,
            "Every 10 seconds in raid, writes to the BepInEx log how many ms per frame each part of SAIN takes. Only does anything on the raid host (the headless when you play through one)"
        );
        SainProfiler.Enabled = ProfilerEnabled.Value;
        ProfilerEnabled.SettingChanged += (_, _) => SainProfiler.Enabled = ProfilerEnabled.Value;

        CorrectVisionTiming = Config.Bind(
            "Fixes",
            "Correct Vision Timing",
            true,
            "SAIN fed EFT's sight check how late each look ran instead of the time since the last look, so every bot built up sight of you much slower than intended. On = fixed (bots spot you faster). Off = old SAIN behaviour"
        );
        LiteScavs.CorrectVisionTiming = CorrectVisionTiming.Value;
        CorrectVisionTiming.SettingChanged += (_, _) => LiteScavs.CorrectVisionTiming = CorrectVisionTiming.Value;

        const string cover = "Cover";
        CoverMinHoldTime = Config.Bind(
            cover,
            "Minimum Time In Cover",
            8f,
            new ConfigDescription(
                "Seconds a bot stays in a cover spot before it will drop it just because you moved. Spotted or hit still makes it leave. 0 = old behaviour",
                new AcceptableValueRange<float>(0f, 30f)
            )
        );
        CoverMinRunDistance = Config.Bind(
            cover,
            "Minimum Distance To Sprint To Cover",
            15f,
            new ConfigDescription(
                "Bots walk to cover closer than this instead of sprinting, so short repositions are quiet. 0 = old behaviour",
                new AcceptableValueRange<float>(0f, 60f)
            )
        );
    }

    public static ConfigEntry<float> CoverMinHoldTime { get; private set; }
    public static ConfigEntry<float> CoverMinRunDistance { get; private set; }

    public static ConfigEntry<bool> CorrectVisionTiming { get; private set; }

    public static ConfigEntry<bool> LiteScavsEnabled { get; private set; }
    public static ConfigEntry<PmcVoiceLevel> PmcVoiceLines { get; private set; }
    public static ConfigEntry<bool> PersonalityVoiceEnabled { get; private set; }
    public static ConfigEntry<bool> SkipIdleLooks { get; private set; }
    public static ConfigEntry<bool> ProfilerEnabled { get; private set; }

    public static ConfigEntry<bool> StationaryEnabled { get; private set; }
    public static ConfigEntry<bool> StationaryForceCanUse { get; private set; }
    public static ConfigEntry<float> StationaryMaxSearchDistance { get; private set; }
    public static ConfigEntry<float> StationaryMinEnemyDistance { get; private set; }
    public static ConfigEntry<float> StationaryLingerTime { get; private set; }

    public static ConfigEntry<bool> OpenEditorButton { get; private set; }

    public static ConfigEntry<KeyboardShortcut> OpenEditorConfigEntry { get; private set; }

    public static SAINPresetClass LoadedPreset
    {
        get { return PresetHandler.LoadedPreset; }
    }

    public void Update()
    {
        PresetSyncWebSocket.Resync();

        ModDetection.ManualUpdate();
        SAINEditor.ManualUpdate();
        DebugGizmos.ManualUpdate();
    }

    public void Start()
    {
        SAINEditor.Init();
    }

    public void OnDestroy()
    {
        PresetSyncWebSocket.Instance?.Close();
    }

    public void LateUpdate()
    {
        SAINEditor.LateUpdate();
    }

    public void OnGUI()
    {
        SAINEditor.OnGUI();
    }
}
