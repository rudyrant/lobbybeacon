using LobbyBeacon.Config;
using LobbyBeacon.Core;
using LobbyBeacon.Modes;
using UnityEngine;

namespace LobbyBeacon.UI;

public sealed class BeaconOverlay
{
    private readonly BeaconConfig _config;
    private Rect _windowRect;
    private Rect _pillRect;
    private bool _initialized;

    public bool IsExpanded { get; set; }

    public BeaconOverlay(BeaconConfig config)
    {
        _config = config;
        IsExpanded = config.OverlayVisibleOnStart.Value;
    }

    public void Toggle() => IsExpanded = !IsExpanded;

    public void Draw(PublisherController? publisher, BeaconController? beacon)
    {
        float scale = ComputeUiScale();
        Matrix4x4 prevMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));

        try
        {
            EnsureRects(scale);

            if (!IsExpanded)
            {
                string pillLabel = beacon != null
                    ? (beacon.IsRegionMismatch ? "[LB: MISMATCH]" : $"[LB: {(beacon.CurrentState.HasValidRoomCode ? beacon.CurrentState.RoomCode : "BEACON")}]")
                    : $"[LB: {(publisher?.CurrentState.HasValidRoomCode == true ? publisher.CurrentState.RoomCode : "PUB")}]";

                Color prevBg = GUI.backgroundColor;
                if (beacon?.IsRegionMismatch == true)
                    GUI.backgroundColor = new Color(0.85f, 0.2f, 0.2f, 0.95f);
                else
                    GUI.backgroundColor = new Color(0.12f, 0.16f, 0.22f, 0.9f);

                if (GUI.Button(_pillRect, pillLabel))
                    IsExpanded = true;

                GUI.backgroundColor = prevBg;
                return;
            }

            _windowRect = GUI.Window(47821, _windowRect, (GUI.WindowFunction)((int id) =>
            {
                DrawWindowContents(publisher, beacon);
                GUI.DragWindow(new Rect(0, 0, _windowRect.width, 26f));
            }), "LobbyBeacon v1.0.0");
        }
        finally
        {
            GUI.matrix = prevMatrix;
        }
    }

    private void EnsureRects(float scale)
    {
        if (_initialized)
            return;

        _initialized = true;
        float startX = OperatingSystem.IsAndroid() ? 48f : 14f;
        float startY = 14f;
        _pillRect = new Rect(startX, startY, 150f, 32f);
        _windowRect = new Rect(startX, startY, 310f, 250f);

        float maxW = Screen.width / scale;
        float maxH = Screen.height / scale;
        _windowRect.x = Mathf.Clamp(_windowRect.x, 4f, Math.Max(4f, maxW - _windowRect.width - 4f));
        _windowRect.y = Mathf.Clamp(_windowRect.y, 4f, Math.Max(4f, maxH - _windowRect.height - 4f));
    }

    private void DrawWindowContents(PublisherController? publisher, BeaconController? beacon)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        GUILayout.BeginVertical();

        if (publisher != null)
            DrawPublisherBody(publisher, now);
        else if (beacon != null)
            DrawBeaconBody(beacon, now);

        GUILayout.EndVertical();
    }

    private void DrawPublisherBody(PublisherController publisher, DateTimeOffset now)
    {
        BeaconState s = publisher.CurrentState;
        GUILayout.BeginHorizontal();
        GUILayout.Label("<b>Mode: PUBLISHER</b>");
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Hide", GUILayout.Width(58f), GUILayout.Height(26f)))
            IsExpanded = false;
        GUILayout.EndHorizontal();

        string code = s.HasValidRoomCode ? s.RoomCode : "------";
        GUILayout.Label($"Code: <b>{code}</b> | Status: {s.Status}");
        GUILayout.Label($"Players: {s.Players}/{s.MaxPlayers} | Region: {SafeText(s.Region)}");
        GUILayout.Label($"Map: {SafeText(s.Map)} | Sync: {publisher.LastSyncInfo}");
        if (!string.IsNullOrEmpty(publisher.LastCopyNotice))
            GUILayout.Label($"<i>{publisher.LastCopyNotice}</i>");

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Copy Invite", GUILayout.Height(30f)))
            publisher.CopyInviteToClipboard();
        if (GUILayout.Button("Publish Now", GUILayout.Height(30f)))
            publisher.ForcePublish();
        GUILayout.EndHorizontal();
    }

    private void DrawBeaconBody(BeaconController beacon, DateTimeOffset now)
    {
        BeaconState s = beacon.CurrentState;
        string effectiveStatus = s.GetEffectiveStatus(now, _config.StaleSeconds.Value, beacon.IsManualOverride);

        GUILayout.BeginHorizontal();
        GUILayout.Label($"<b>Mode: BEACON</b>{(beacon.IsPaused ? " (PAUSED)" : "")}");
        GUILayout.FlexibleSpace();
        if (GUILayout.Button("Hide", GUILayout.Width(58f), GUILayout.Height(26f)))
            IsExpanded = false;
        GUILayout.EndHorizontal();

        if (beacon.IsRegionMismatch)
        {
            Color prev = GUI.color;
            GUI.color = new Color(1f, 0.35f, 0.35f, 1f);
            GUILayout.Label($"<b>REGION MISMATCH: Local={SafeText(beacon.LocalRegionName)} vs Host={SafeText(s.Region)}</b>");
            GUI.color = prev;
        }

        string code = s.HasValidRoomCode ? s.RoomCode : "------";
        GUILayout.Label($"Target: <b>{code}</b> | Status: {effectiveStatus}");
        GUILayout.Label($"EHR Players: {s.Players}/{s.MaxPlayers} | Region: {SafeText(s.Region)}");
        GUILayout.Label($"Sync: {beacon.GetSyncSourceDescription(now)} | HTTP: {(beacon.IsHttpListening ? $":{beacon.HttpListenPort}" : "Off")}");

        string uptime = FormatMmSs(beacon.LobbyUptimeSeconds);
        double cd = beacon.NextChatCooldownSeconds;
        GUILayout.Label($"Uptime: {uptime} / 10m 00s | Chat CD: {cd:0.0}s (Q:{beacon.QueuedChatCount})");

        GUILayout.Space(4f);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button(beacon.IsPaused ? "Resume" : "Pause", GUILayout.Height(30f)))
            beacon.TogglePause();
        if (GUILayout.Button("Send Now", GUILayout.Height(30f)))
            beacon.QueueImmediateAnnouncement();
        GUILayout.EndHorizontal();

        GUILayout.Space(2f);
        GUILayout.BeginHorizontal();
        if (GUILayout.Button($"AutoPub:{OnOff(_config.AutoMakePublic.Value)}", GUILayout.Height(26f)))
            _config.AutoMakePublic.Value = !_config.AutoMakePublic.Value;
        if (GUILayout.Button($"Rotate:{OnOff(_config.AutoRotateWhenFull.Value)}", GUILayout.Height(26f)))
            _config.AutoRotateWhenFull.Value = !_config.AutoRotateWhenFull.Value;
        if (GUILayout.Button($"Rehost:{OnOff(_config.AutoRehostOnTimeout.Value)}", GUILayout.Height(26f)))
            _config.AutoRehostOnTimeout.Value = !_config.AutoRehostOnTimeout.Value;
        GUILayout.EndHorizontal();
    }

    private static float ComputeUiScale()
    {
        if (OperatingSystem.IsAndroid())
        {
            float byHeight = Screen.height / 640f;
            float byDpi = Screen.dpi > 0 ? Screen.dpi / 210f : 1.35f;
            return Mathf.Clamp(Mathf.Max(byHeight, byDpi), 1.0f, 2.5f);
        }
        return Mathf.Clamp(Screen.height / 1080f, 1.0f, 1.8f);
    }

    private static string SafeText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "-" : value;

    private static string OnOff(bool v) => v ? "ON" : "OFF";

    private static string FormatMmSs(double totalSeconds)
    {
        int sec = Math.Max(0, (int)totalSeconds);
        return $"{sec / 60}m {sec % 60:00}s";
    }
}
