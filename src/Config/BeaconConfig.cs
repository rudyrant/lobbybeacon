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

    public ConfigEntry<float> MinChatIntervalSeconds { get; }
    public ConfigEntry<float> JoinGreetingDelaySeconds { get; }
    public ConfigEntry<float> ReminderIntervalSeconds { get; }
    public ConfigEntry<bool> AutoMakePublic { get; }
    public ConfigEntry<bool> AutoRotateWhenFull { get; }
    public ConfigEntry<int> RotateGraceSeconds { get; }
    public ConfigEntry<bool> AutoRehostOnTimeout { get; }

    public ConfigEntry<string> TemplateOpen { get; }
    public ConfigEntry<string> TemplateInGame { get; }
    public ConfigEntry<string> TemplateClosed { get; }

    public BeaconConfig(ConfigFile config)
    {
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

        MinChatIntervalSeconds = config.Bind(
            "Beacon",
            "MinChatIntervalSeconds",
            3.5f,
            "Minimum seconds between public chat messages (clamped >= 3.2s for official server safety).");

        JoinGreetingDelaySeconds = config.Bind(
            "Beacon",
            "JoinGreetingDelaySeconds",
            3.5f,
            "Debounce window in seconds after a player joins before greeting.");

        ReminderIntervalSeconds = config.Bind(
            "Beacon",
            "ReminderIntervalSeconds",
            35.0f,
            "Seconds between periodic lobby reminders when at least one non-host player is present.");

        AutoMakePublic = config.Bind(
            "Beacon",
            "AutoMakePublic",
            true,
            "Automatically mark the beacon lobby public 2.5s after lobby creation.");

        AutoRotateWhenFull = config.Bind(
            "Beacon",
            "AutoRotateWhenFull",
            false,
            "Politely kick (never ban) the oldest non-host player after RotateGraceSeconds when near capacity.");

        RotateGraceSeconds = config.Bind(
            "Beacon",
            "RotateGraceSeconds",
            45,
            "Minimum stay in seconds before a player can be rotated out when AutoRotateWhenFull is enabled.");

        AutoRehostOnTimeout = config.Bind(
            "Beacon",
            "AutoRehostOnTimeout",
            false,
            "Automatically create a fresh online lobby (5-10s backoff, max 5 retries) after idle timeout or unexpected disconnect.");

        TemplateOpen = config.Bind(
            "Beacon",
            "TemplateOpen",
            TemplateFormatter.DefaultTemplateOpen,
            "Chat template when EHR lobby is InLobby (truncated cleanly to <= 100 chars).");

        TemplateInGame = config.Bind(
            "Beacon",
            "TemplateInGame",
            TemplateFormatter.DefaultTemplateInGame,
            "Chat template when EHR lobby is InGame (truncated cleanly to <= 100 chars).");

        TemplateClosed = config.Bind(
            "Beacon",
            "TemplateClosed",
            TemplateFormatter.DefaultTemplateClosed,
            "Chat template when EHR lobby is Closed/Stale (truncated cleanly to <= 100 chars).");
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
