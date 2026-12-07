using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using LobbyBeacon.Config;
using LobbyBeacon.Modes;
using LobbyBeacon.Patches;
using LobbyBeacon.UI;
using UnityEngine;

namespace LobbyBeacon;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInDependency(EhrPluginGuid, BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Plugin : BasePlugin
{
    public const string PluginGuid = "com.custom.lobbybeacon";
    public const string PluginName = "LobbyBeacon";
    public const string PluginVersion = "1.0.0";
    public const string EhrPluginGuid = "com.gurge44.endlesshostroles";

    internal static new ManualLogSource Log { get; private set; } = null!;
    internal static new BeaconConfig Config { get; private set; } = null!;
    internal static PublisherController? Publisher { get; private set; }
    internal static BeaconController? Beacon { get; private set; }
    internal static BeaconOverlay? Overlay { get; private set; }
    internal static BeaconRunner? Runner { get; private set; }

    private Harmony? _harmony;

    internal static void PostToMainThread(Action action)
    {
        var runner = Runner;
        if (runner != null)
            runner.EnqueueMainThread(action);
        else
            action();
    }

    public override void Load()
    {
        Log = base.Log;
        Config = new BeaconConfig(base.Config);

        bool hasEhr = IL2CPPChainloader.Instance?.Plugins?.ContainsKey(EhrPluginGuid) == true;
        PluginRunMode resolvedMode = Config.Mode.Value switch
        {
            PluginRunMode.Publisher => PluginRunMode.Publisher,
            PluginRunMode.Beacon => PluginRunMode.Beacon,
            _ => hasEhr ? PluginRunMode.Publisher : PluginRunMode.Beacon
        };

        ClassInjector.RegisterTypeInIl2Cpp<BeaconRunner>();
        var runnerGo = new GameObject("LobbyBeaconRunner");
        UnityEngine.Object.DontDestroyOnLoad(runnerGo);
        runnerGo.hideFlags = HideFlags.HideAndDontSave;
        Runner = runnerGo.AddComponent<BeaconRunner>();

        Action<string> safeLogInfo = msg => PostToMainThread(() => Log.LogInfo(msg));
        Action<string> safeLogError = msg => PostToMainThread(() => Log.LogError(msg));

        Overlay = new BeaconOverlay(Config, safeLogInfo);

        _harmony = new Harmony(PluginGuid);
        _harmony.CreateClassProcessor(typeof(CommonLifecyclePatches)).Patch();

        if (resolvedMode == PluginRunMode.Publisher)
        {
            Publisher = new PublisherController(
                Config,
                safeLogInfo,
                safeLogError);
            _harmony.CreateClassProcessor(typeof(PublisherLifecyclePatches)).Patch();
            Log.LogInfo($"LobbyBeacon v{PluginVersion} started in PUBLISHER mode (EHR detected={hasEhr}).");
        }
        else
        {
            Beacon = new BeaconController(
                Config,
                safeLogInfo,
                safeLogError,
                () => Overlay?.Toggle());
            _harmony.CreateClassProcessor(typeof(BeaconChatPatches)).Patch();
            Log.LogInfo($"LobbyBeacon v{PluginVersion} started in BEACON mode (EHR detected={hasEhr}).");
        }
    }

    public override bool Unload()
    {
        try
        {
            Beacon?.Dispose();
            _harmony?.UnpatchSelf();
            if (Runner != null)
                UnityEngine.Object.Destroy(Runner.gameObject);
        }
        catch (Exception ex)
        {
            Log?.LogError($"Unload error: {ex}");
        }
        return base.Unload();
    }
}
