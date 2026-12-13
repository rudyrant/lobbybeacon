using BepInEx;
using BepInEx.Configuration;
using LobbyBeacon.Core;
using UnityEngine;

namespace LobbyBeacon.Config;

public enum PluginRunMode
{
    Auto,
    Beacon,
    Publisher
}

public sealed class BeaconConfig
{
    private readonly ConfigFile _configFile;

    public ConfigEntry<PluginRunMode> Mode { get; }
    public ConfigEntry<string> ModName { get; }
    public ConfigEntry<KeyCode> OverlayToggleKey { get; }
    public ConfigEntry<KeyCode> CopyInviteKey { get; }
    public ConfigEntry<bool> OverlayVisibleOnStart { get; }

    public ConfigEntry<bool> EnableSharedFile { get; }
    public ConfigEntry<string> StateFilePath { get; }
    public ConfigEntry<string> PushUrl { get; }
    public ConfigEntry<int> HttpListenPort { get; }
    public ConfigEntry<bool> AllowLanHttp { get; }
    public ConfigEntry<string> Token { get; }
    public ConfigEntry<int> StaleSeconds { get; }

    public ConfigEntry<int> MinPlayersForAutoChat { get; }
    public ConfigEntry<float> MinChatIntervalSeconds { get; }
    public ConfigEntry<float> JoinGreetingDelaySeconds { get; }
    public ConfigEntry<float> ReminderIntervalSeconds { get; }
    public ConfigEntry<bool> AutoHostOnStartup { get; }
    public ConfigEntry<string> PreferredRegion { get; }
    public ConfigEntry<string> PreferredMap { get; }
    public ConfigEntry<string> PreferredLobbyTag { get; }
    public ConfigEntry<bool> SyncHostNameToCode { get; }
    public ConfigEntry<string> FallbackHostName { get; }
    public ConfigEntry<bool> EnableAntiSpamModeration { get; }
    public ConfigEntry<int> SpamKickStrikes { get; }
    public ConfigEntry<bool> KickInsultsImmediately { get; }
    public ConfigEntry<bool> BanOnRejoinSpam { get; }
    public ConfigEntry<float> ReactiveReplyCooldownSeconds { get; }
    public ConfigEntry<int> RotateMinPlayers { get; }
    public ConfigEntry<bool> BatchDropEnabled { get; }
    public ConfigEntry<int> ColdHostMaxPlayers { get; }
    public ConfigEntry<int> WarmHostPausePlayers { get; }
    public ConfigEntry<int> BatchTriggerPlayers { get; }
    public ConfigEntry<int> BatchEarlyTriggerPlayers { get; }
    public ConfigEntry<int> BatchEarlyHoldSeconds { get; }
    public ConfigEntry<int> BatchDropDurationSeconds { get; }
    public ConfigEntry<bool> AutoAdaptiveMap { get; }
    public ConfigEntry<string> ColdHostMap { get; }
    public ConfigEntry<int> WarmHostMapPlayers { get; }
    public ConfigEntry<bool> AutoMakePublic { get; }
    public ConfigEntry<bool> AutoStartAtNineMinutes { get; }
    public ConfigEntry<int> AutoStartElapsedSeconds { get; }
    public ConfigEntry<bool> AutoRotateWhenFull { get; }
    public ConfigEntry<int> RotateGraceSeconds { get; }
    public ConfigEntry<bool> AutoRehostOnTimeout { get; }

    public ConfigEntry<string> TemplateOpen { get; }
    public ConfigEntry<string> TemplateBatchDrop { get; }
    public ConfigEntry<string> TemplateInGame { get; }
    public ConfigEntry<string> TemplateClosed { get; }

    public void Save() => _configFile.Save();

    public BeaconConfig(ConfigFile config)
    {
        _configFile = config;
        bool isAndroid = OperatingSystem.IsAndroid();
        string defaultStatePath = GetDefaultStateFilePath(isAndroid);
        string defaultPushUrl = isAndroid ? "http://127.0.0.1:47821/update" : "";
        int defaultListenPort = isAndroid ? 47821 : 0;

        Mode = config.Bind(
            "General",
            "Mode",
            PluginRunMode.Auto,
            "Plugin mode: Auto (Publisher if EHR is installed, otherwise Beacon), Beacon, or Publisher.");

        ModName = config.Bind(
            "General",
            "ModName",
            "EHR",
            "Mod display name used in chat templates and invite strings.");

        OverlayToggleKey = config.Bind(
            "General",
            "OverlayToggleKey",
            KeyCode.F8,
            "Keyboard hotkey to toggle the HUD overlay.");

        CopyInviteKey = config.Bind(
            "General",
            "CopyInviteKey",
            KeyCode.F9,
            "Keyboard hotkey in Publisher mode to copy the formatted lobby invite.");

        OverlayVisibleOnStart = config.Bind(
            "General",
            "OverlayVisibleOnStart",
            true,
            "Whether the HUD panel starts expanded (collapse anytime to a compact [LB] pill).");

        EnableSharedFile = config.Bind(
            "Sync",
            "EnableSharedFile",
            true,
            "Enable reading/writing shared state.json on disk.");

        StateFilePath = config.Bind(
            "Sync",
            "StateFilePath",
            defaultStatePath,
            "Path to shared state.json file.");

        PushUrl = config.Bind(
            "Sync",
            "PushUrl",
            defaultPushUrl,
            "Publisher HTTP endpoint to POST state JSON (e.g., http://127.0.0.1:47821/update for Android Dual Apps, or LAN IP). Empty disables HTTP push.");

        HttpListenPort = config.Bind(
            "Sync",
            "HttpListenPort",
            defaultListenPort,
            "Beacon embedded HTTP listener port for POST /update (0 disables; 47821 default on Android for Dual Apps).");

        AllowLanHttp = config.Bind(
            "Sync",
            "AllowLanHttp",
            !isAndroid,
            "Allow embedded HTTP listener to bind all network interfaces (0.0.0.0) for LAN sync. False on Android by default so Dual Apps binds strictly to 127.0.0.1 unless a Token is set or AllowLanHttp is enabled.");

        Token = config.Bind(
            "Sync",
            "Token",
            "",
            "Optional shared secret sent/checked via X-Beacon-Token header.");

        StaleSeconds = config.Bind(
            "Sync",
            "StaleSeconds",
            120,
            "Seconds after which synced state is treated as stale/closed unless manually overridden via /bcode.");

        MinPlayersForAutoChat = config.Bind(
            "Beacon",
            "MinPlayersForAutoChat",
            AutoChatPolicy.DefaultMinPlayers,
            "Minimum players in the Beacon lobby (including host) before sending any automated chat announcements. Manual /bpost still works.");

        MinChatIntervalSeconds = config.Bind(
            "Beacon",
            "MinChatIntervalSeconds",
            4.5f,
            "Minimum seconds between public chat messages (clamped >= 4.5s for official server safety).");

        JoinGreetingDelaySeconds = config.Bind(
            "Beacon",
            "JoinGreetingDelaySeconds",
            3.5f,
            "Debounce window in seconds after a player joins before greeting.");

        ReminderIntervalSeconds = config.Bind(
            "Beacon",
            "ReminderIntervalSeconds",
            35.0f,
            "Seconds between periodic lobby reminders when the Beacon lobby meets MinPlayersForAutoChat.");

        AutoHostOnStartup = config.Bind(
            "Beacon",
            "AutoHostOnStartup",
            true,
            "Automatically create the initial vanilla lobby after signing in at the main menu.");

        PreferredRegion = config.Bind(
            "Beacon",
            "PreferredRegion",
            "North America",
            "Region to select when creating a lobby. Matches part of a region name, ignoring case. Leave blank to keep the current region.");

        PreferredMap = config.Bind("Beacon", "PreferredMap", "Polus", "Map to use for Beacon lobbies.");
        PreferredLobbyTag = config.Bind("Beacon", "PreferredLobbyTag", "None", "Matchmaking tag to use when hosting.");
        SyncHostNameToCode = config.Bind("Beacon", "SyncHostNameToCode", true, "Show the target lobby code in the host name.");
        FallbackHostName = config.Bind("Beacon", "FallbackHostName", "READ CHAT", "Host name to use when the target lobby is closed or stale.");
        EnableAntiSpamModeration = config.Bind("Beacon", "EnableAntiSpamModeration", true, "Moderate abusive chat and repeated requests to start.");
        SpamKickStrikes = config.Bind("Beacon", "SpamKickStrikes", 2, "Number of start-spam messages that trigger a kick.");
        KickInsultsImmediately = config.Bind("Beacon", "KickInsultsImmediately", true, "Kick players immediately for abusive chat.");
        BanOnRejoinSpam = config.Bind("Beacon", "BanOnRejoinSpam", true, "Ban previously kicked players who resume spam or abuse in the same lobby.");
        ReactiveReplyCooldownSeconds = config.Bind("Beacon", "ReactiveReplyCooldownSeconds", 12.0f, "Minimum seconds between redirects triggered by start spam.");
        RotateMinPlayers = config.Bind("Beacon", "RotateMinPlayers", 10, "Minimum total players before rotating lobby slots.");
        BatchDropEnabled = config.Bind("Beacon", "BatchDropEnabled", true, "When Host is cold (<= ColdHostMaxPlayers), wait silently for Beacon to fill up before advertising as a synchronized wave.");
        ColdHostMaxPlayers = config.Bind("Beacon", "ColdHostMaxPlayers", 3, "Host player count at or below which Host is treated as cold (hides player count and uses Fill-then-Drop + ColdHostMap).");
        WarmHostPausePlayers = config.Bind("Beacon", "WarmHostPausePlayers", 13, "Pause automated Beacon chat when Host reaches this player count or higher.");
        BatchTriggerPlayers = config.Bind("Beacon", "BatchTriggerPlayers", 12, "Beacon player count that immediately triggers Batch Drop advertising when Host is cold.");
        BatchEarlyTriggerPlayers = config.Bind("Beacon", "BatchEarlyTriggerPlayers", 8, "Safety-valve Beacon player count that triggers Batch Drop if held for BatchEarlyHoldSeconds.");
        BatchEarlyHoldSeconds = config.Bind("Beacon", "BatchEarlyHoldSeconds", 45, "Seconds at or above BatchEarlyTriggerPlayers before firing Batch Drop early.");
        BatchDropDurationSeconds = config.Bind("Beacon", "BatchDropDurationSeconds", 45, "Maximum seconds to advertise a Batch Drop wave before cleanly rehosting Beacon for the next wave.");
        AutoAdaptiveMap = config.Bind("Beacon", "AutoAdaptiveMap", true, "Automatically switch Beacon to ColdHostMap (Skeld) when Host is cold and back to PreferredMap (Polus) once Host reaches WarmHostMapPlayers.");
        ColdHostMap = config.Bind("Beacon", "ColdHostMap", "Skeld", "Map to use for Beacon while Host is cold.");
        WarmHostMapPlayers = config.Bind("Beacon", "WarmHostMapPlayers", 6, "Host player count at or above which AutoAdaptiveMap switches Beacon live back to PreferredMap.");

        AutoMakePublic = config.Bind(
            "Beacon",
            "AutoMakePublic",
            true,
            "Automatically mark the beacon lobby public 2.5s after lobby creation.");

        AutoStartAtNineMinutes = config.Bind(
            "Beacon",
            "AutoStartAtNineMinutes",
            true,
            "Start and immediately end a match to reset the Beacon lobby timer when 60 seconds remain.");

        AutoStartElapsedSeconds = config.Bind(
            "Beacon",
            "AutoStartElapsedSeconds",
            540,
            "Elapsed lobby seconds before resetting the timer when a live countdown is unavailable.");

        AutoRotateWhenFull = config.Bind(
            "Beacon",
            "AutoRotateWhenFull",
            true,
            "Rotate out the oldest non-host player after RotateGraceSeconds when the lobby reaches RotateMinPlayers.");

        RotateGraceSeconds = config.Bind(
            "Beacon",
            "RotateGraceSeconds",
            45,
            "Minimum stay in seconds before a player can be rotated out when AutoRotateWhenFull is enabled.");

        AutoRehostOnTimeout = config.Bind(
            "Beacon",
            "AutoRehostOnTimeout",
            false,
            "Automatically create a fresh online lobby after idle timeout or unexpected disconnect. Retry after 5–10 seconds for the first five attempts, then after 60 seconds.");

        TemplateOpen = config.Bind(
            "Beacon",
            "TemplateOpen",
            TemplateFormatter.DefaultTemplateOpen,
            "Chat template when EHR lobby is InLobby (truncated cleanly to <= 75 chars).");

        TemplateBatchDrop = config.Bind(
            "Beacon",
            "TemplateBatchDrop",
            TemplateFormatter.DefaultTemplateBatchDrop,
            "Chat template used during a Cold-Host Batch Drop wave (<= 75 chars).");

        TemplateInGame = config.Bind(
            "Beacon",
            "TemplateInGame",
            TemplateFormatter.DefaultTemplateInGame,
            "Chat template when EHR lobby is InGame (truncated cleanly to <= 75 chars).");

        TemplateClosed = config.Bind(
            "Beacon",
            "TemplateClosed",
            TemplateFormatter.DefaultTemplateClosed,
            "Chat template when EHR lobby is Closed/Stale (truncated cleanly to <= 75 chars).");
    }

    public double EffectiveMinChatIntervalSeconds =>
        Math.Max(ChatRateLimiter.HardMinIntervalSeconds, MinChatIntervalSeconds.Value);

    private static string GetDefaultStateFilePath(bool isAndroid)
    {
        if (isAndroid)
        {
            string? starData = Environment.GetEnvironmentVariable("STAR_DATA_PATH");
            if (!string.IsNullOrWhiteSpace(starData))
                return Path.Combine(starData, "AmongUsLobbyBeacon", "state.json");

            if (!string.IsNullOrWhiteSpace(Paths.ConfigPath))
                return Path.Combine(Paths.ConfigPath, "AmongUsLobbyBeacon", "state.json");
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            localAppData = Paths.ConfigPath;

        return Path.Combine(localAppData, "AmongUsLobbyBeacon", "state.json");
    }
}
