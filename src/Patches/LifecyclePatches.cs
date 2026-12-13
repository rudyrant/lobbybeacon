using HarmonyLib;
using InnerNet;
using LobbyBeacon.Core;

namespace LobbyBeacon.Patches;

[HarmonyPatch]
internal static class CommonLifecyclePatches
{
    [HarmonyPatch(typeof(LobbyBehaviour), nameof(LobbyBehaviour.Start))]
    [HarmonyPostfix]
    private static void LobbyStartPostfix()
    {
        try
        {
            Plugin.Publisher?.OnLobbyStart();
            Plugin.Beacon?.OnLobbyStart();
            QueueBeaconStatusRefresh();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"LobbyStartPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(LobbyBehaviour), nameof(LobbyBehaviour.OnDestroy))]
    [HarmonyPostfix]
    private static void LobbyDestroyPostfix() => QueueBeaconStatusRefresh();

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerJoined))]
    [HarmonyPostfix]
    private static void OnPlayerJoinedPostfix(ClientData data)
    {
        try
        {
            Plugin.Publisher?.OnPlayersChanged();
            Plugin.Beacon?.OnPlayerJoined(data);
            QueueBeaconStatusRefresh();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnPlayerJoinedPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerLeft))]
    [HarmonyPostfix]
    private static void OnPlayerLeftPostfix(ClientData data)
    {
        try
        {
            Plugin.Publisher?.OnPlayersChanged();
            Plugin.Beacon?.OnPlayerLeft(data);
            QueueBeaconStatusRefresh();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnPlayerLeftPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnDisconnected))]
    [HarmonyPostfix]
    private static void OnDisconnectedPostfix(AmongUsClient __instance)
    {
        try
        {
            DisconnectReasons reason = __instance != null
                ? __instance.LastDisconnectReason
                : DisconnectReasons.Unknown;
            string? customReason = __instance != null
                ? __instance.LastCustomDisconnect
                : null;
            Plugin.Publisher?.OnDisconnected();
            Plugin.Beacon?.OnDisconnected(reason, customReason);
            QueueBeaconStatusRefresh();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnDisconnectedPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.Start))]
    [HarmonyPostfix]
    private static void ShipStartPostfix()
    {
        try
        {
            Plugin.Publisher?.OnGameStart();
            QueueBeaconStatusRefresh();
            Plugin.Beacon?.OnGameStart();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"ShipStartPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined))]
    [HarmonyPostfix]
    private static void OnGameJoinedPostfix()
    {
        try
        {
            Plugin.Publisher?.OnGameJoined();
            QueueBeaconStatusRefresh();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnGameJoinedPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameEnd))]
    [HarmonyPostfix]
    private static void OnGameEndPostfix()
    {
        try
        {
            Plugin.Publisher?.OnGameEnd();
            QueueBeaconStatusRefresh();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnGameEndPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(InnerNetClient), nameof(InnerNetClient.ChangeGamePublic))]
    [HarmonyPostfix]
    private static void ChangeGamePublicPostfix() => QueueBeaconStatusRefresh();

    private static void QueueBeaconStatusRefresh()
    {
        if (Plugin.Beacon is { } beacon)
            Plugin.PostToMainThread(beacon.RefreshLobbyStatus);
    }
}

[HarmonyPatch]
internal static class BeaconChatPatches
{
    [HarmonyPatch(typeof(ChatController), nameof(ChatController.AddChat))]
    [HarmonyPostfix]
    private static void ChatReceivedPostfix(PlayerControl sourcePlayer, string chatText)
    {
        try
        {
            Plugin.Beacon?.OnChatReceived(sourcePlayer, chatText);
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"ChatReceivedPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(ChatController), nameof(ChatController.SendChat))]
    [HarmonyPrefix]
    private static bool ChatSendPrefix(ChatController __instance)
    {
        try
        {
            if (Plugin.Beacon == null || __instance == null || __instance.freeChatField == null)
                return true;

            string? text = __instance.freeChatField.Text;
            if (!CommandParser.IsBeaconCommand(text))
                return true;

            if (Plugin.Beacon.TryHandleChatCommand(text))
            {
                __instance.freeChatField.Clear();
                return false;
            }
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"ChatSendPrefix error: {ex}");
        }
        return true;
    }
}
