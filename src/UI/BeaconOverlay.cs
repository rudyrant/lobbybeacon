using LobbyBeacon.Config;
using LobbyBeacon.Core;
using LobbyBeacon.Modes;
using UnityEngine;

namespace LobbyBeacon.UI;

public sealed class BeaconOverlay
{
    private const float WindowWidth = 310f;
    private const float PillWidth = 150f;
    private const float PillHeight = 32f;

    private readonly BeaconConfig _config;
    private Rect _windowRect;
    private Rect _pillRect;
    private bool _initialized;
    private int _lastScreenWidth;
    private int _lastScreenHeight;

    // Cached IL2CPP delegate & layout options avoid per-frame managed->native delegate allocations in OnGUI.
    private GUI.WindowFunction? _windowDelegate;
    private GUILayoutOption[]? _windowOptions;
    private PublisherController? _drawPublisher;
    private BeaconController? _drawBeacon;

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
            EnsureAndClampRects(scale);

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

            _drawPublisher = publisher;
            _drawBeacon = beacon;
            _windowDelegate ??= (GUI.WindowFunction)(Action<int>)DrawWindowCallback;
            _windowOptions ??= new[] { GUILayout.Width(WindowWidth) };

            // Reset height to 0 so GUILayout.Window auto-fits both normal and REGION MISMATCH layouts without clipping.
            var layoutRect = new Rect(_windowRect.x, _windowRect.y, WindowWidth, 0f);
            _windowRect = GUILayout.Window(47821, layoutRect, _windowDelegate, "LobbyBeacon v1.0.0", _windowOptions);
            ClampRectToScreen(ref _windowRect, scale);
        }
        finally
        {
            _drawPublisher = null;
            _drawBeacon = null;
            GUI.matrix = prevMatrix;
        }
    }

    private void DrawWindowCallback(int id)
    {
        DrawWindowContents(_drawPublisher, _drawBeacon);
        GUI.DragWindow(new Rect(0f, 0f, WindowWidth, 26f));
    }

    private void EnsureAndClampRects(float scale)
    {
        int sw = Screen.width;
        int sh = Screen.height;

        if (!_initialized)
        {
            _initialized = true;
            float startX = OperatingSystem.IsAndroid() ? 48f : 14f;
            float startY = 14f;
            _pillRect = new Rect(startX, startY, PillWidth, PillHeight);
            _windowRect = new Rect(startX, startY, WindowWidth, 250f);
            _lastScreenWidth = sw;
            _lastScreenHeight = sh;
            ClampRectToScreen(ref _pillRect, scale);
            ClampRectToScreen(ref _windowRect, scale);
            return;
        }

        if (sw != _lastScreenWidth || sh != _lastScreenHeight)
        {
            _lastScreenWidth = sw;
            _lastScreenHeight = sh;
            ClampRectToScreen(ref _pillRect, scale);
            ClampRectToScreen(ref _windowRect, scale);
        }
    }

    private static void ClampRectToScreen(ref Rect rect, float scale)
    {
        float maxW = Screen.width / scale;
        float maxH = Screen.height / scale;
        float height = rect.height > 0f ? rect.height : 120f;
        rect.x = Mathf.Clamp(rect.x, 4f, Math.Max(4f, maxW - rect.width - 4f));
        rect.y = Mathf.Clamp(rect.y, 4f, Math.Max(4f, maxH - height - 4f));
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
        double age = publisher.SecondsSinceLastPublish(now);
        string syncText = age >= 0 ? $"{publisher.LastSyncInfo} ({(int)age}s ago)" : publisher.LastSyncInfo;

        GUILayout.Label($"Code: <b>{code}</b> | Status: {s.Status}");
        GUILayout.Label($"Players: {s.Players}/{s.MaxPlayers} | Region: {SafeText(s.Region)}");
        GUILayout.Label($"Map: {SafeText(s.Map)} | Sync: {syncText}");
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
        GUILayout.Label($"Sync: {beacon.GetSyncSourceDescription(now)} | HTTP: {beacon.HttpStatusLabel}");

        string uptimeText = beacon.IsHostingBeaconLobby
            ? $"{FormatMmSs(beacon.LobbyUptimeSeconds)} / {FormatMmSs(beacon.MaxLobbySeconds)}"
            : "Not in lobby";
        double cd = beacon.NextChatCooldownSeconds;
        GUILayout.Label($"Uptime: {uptimeText} | Chat CD: {cd:0.0}s (Q:{beacon.QueuedChatCount})");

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
