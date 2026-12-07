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
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"LobbyStartPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnPlayerJoined))]
    [HarmonyPostfix]
    private static void OnPlayerJoinedPostfix(ClientData data)
    {
        try
        {
            Plugin.Publisher?.OnPlayersChanged();
            Plugin.Beacon?.OnPlayerJoined(data);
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
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnDisconnectedPostfix error: {ex}");
        }
    }
}

[HarmonyPatch]
internal static class PublisherLifecyclePatches
{
    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameJoined))]
    [HarmonyPostfix]
    private static void OnGameJoinedPostfix()
    {
        try
        {
            Plugin.Publisher?.OnGameJoined();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnGameJoinedPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(ShipStatus), nameof(ShipStatus.Start))]
    [HarmonyPostfix]
    private static void ShipStartPostfix()
    {
        try
        {
            Plugin.Publisher?.OnGameStart();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"ShipStartPostfix error: {ex}");
        }
    }

    [HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.OnGameEnd))]
    [HarmonyPostfix]
    private static void OnGameEndPostfix()
    {
        try
        {
            Plugin.Publisher?.OnGameEnd();
        }
        catch (Exception ex)
        {
            Plugin.Log.LogError($"OnGameEndPostfix error: {ex}");
        }
    }
}

[HarmonyPatch]
internal static class BeaconChatPatches
{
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
