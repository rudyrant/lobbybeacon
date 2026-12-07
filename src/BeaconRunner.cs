using System.Collections.Concurrent;
using Il2CppInterop.Runtime.Attributes;
using UnityEngine;

namespace LobbyBeacon;

public sealed class BeaconRunner : MonoBehaviour
{
    private readonly ConcurrentQueue<Action> _mainThreadQueue = new();

    public BeaconRunner(IntPtr ptr) : base(ptr) { }

    [HideFromIl2Cpp]
    public void EnqueueMainThread(Action action) => _mainThreadQueue.Enqueue(action);

    private void Update()
    {
        try
        {
            while (_mainThreadQueue.TryDequeue(out var action))
                action();

            if (Plugin.Config != null)
            {
                if (Input.GetKeyDown(Plugin.Config.OverlayToggleKey.Value))
                    Plugin.Overlay?.Toggle();

                if (Plugin.Publisher != null && Input.GetKeyDown(Plugin.Config.CopyInviteKey.Value))
                    Plugin.Publisher.CopyInviteToClipboard();
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            Plugin.Publisher?.Tick(now);
            Plugin.Beacon?.Tick(now);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"BeaconRunner.Update error: {ex}");
        }
    }

    private void OnGUI()
    {
        try
        {
            Plugin.Overlay?.Draw(Plugin.Publisher, Plugin.Beacon);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"BeaconRunner.OnGUI error: {ex}");
        }
    }

    private void OnApplicationQuit() => Cleanup();

    private void OnDestroy() => Cleanup();

    private static void Cleanup()
    {
        try
        {
            Plugin.Beacon?.Dispose();
        }
        catch
        {
            // Ignore shutdown disposal errors.
        }
    }
}
