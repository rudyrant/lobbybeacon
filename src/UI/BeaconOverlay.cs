using LobbyBeacon.Config;
using LobbyBeacon.Core;
using LobbyBeacon.Modes;
using UnityEngine;

namespace LobbyBeacon.UI;

public sealed class BeaconOverlay
{
    private const float BaseWindowWidth = 304f;
    private const float BasePillWidth = 156f;
    private const float BasePillHeight = 32f;

    private readonly BeaconConfig _config;
    private readonly Action<string>? _logInfo;

    private Vector2 _pos;
    private bool _posInitialized;
    private bool _dragging;
    private Vector2 _dragOffset;
    private float _lastScale = -1f;
    private bool _stylesBuilt;
    private bool _loggedInit;

    private Font? _resolvedFont;
    private GUIContent? _measureContent;

    private GUIStyle? _windowBgStyle;
    private GUIStyle? _headerBgStyle;
    private GUIStyle? _warnBgStyle;
    private GUIStyle? _titleStyle;
    private GUIStyle? _labelStyle;
    private GUIStyle? _warnLabelStyle;
    private GUIStyle? _btnNormalStyle;
    private GUIStyle? _btnActiveStyle;
    private GUIStyle? _btnHideStyle;
    private GUIStyle? _pillNormalStyle;
    private GUIStyle? _pillWarnStyle;

    public bool IsExpanded { get; set; }

    public BeaconOverlay(BeaconConfig config, Action<string>? logInfo = null)
    {
        _config = config;
        _logInfo = logInfo;
        IsExpanded = config.OverlayVisibleOnStart.Value;
    }

    public void Toggle() => IsExpanded = !IsExpanded;

    public void Draw(PublisherController? publisher, BeaconController? beacon)
    {
        if (Screen.width <= 0 || Screen.height <= 0)
            return;

        float scale = ComputeUiScale();
        EnsureStyles(scale);

        if (!_posInitialized)
        {
            _posInitialized = true;
            float startX = (OperatingSystem.IsAndroid() ? 22f : 14f) * scale;
            float startY = 14f * scale;
            _pos = new Vector2(startX, startY);
        }

        if (!IsExpanded)
        {
            DrawCollapsedPill(publisher, beacon, scale);
            return;
        }

        DrawExpandedPanel(publisher, beacon, scale);
    }

    private void DrawCollapsedPill(PublisherController? publisher, BeaconController? beacon, float scale)
    {
        float pillW = Mathf.Min(BasePillWidth * scale, Screen.width - 8f);
        float pillH = BasePillHeight * scale;
        ClampPosition(pillW, pillH);

        bool beaconWarn = beacon != null && (beacon.IsRegionMismatch || beacon.FreeChatBlockReason != null);
        string pillLabel = beacon != null
            ? (beacon.FreeChatBlockReason != null
                ? "[LB: NO CHAT]"
                : beacon.IsRegionMismatch
                    ? "[LB: MISMATCH]"
                    : $"[LB: {(beacon.CurrentState.HasValidRoomCode ? beacon.CurrentState.RoomCode : "BEACON")}]")
            : $"[LB: {(publisher?.CurrentState.HasValidRoomCode == true ? publisher.CurrentState.RoomCode : "PUB")}]";

        var rect = new Rect(_pos.x, _pos.y, pillW, pillH);
        GUIStyle style = beaconWarn ? _pillWarnStyle! : _pillNormalStyle!;
        if (GUI.Button(rect, pillLabel, style))
            IsExpanded = true;
    }

    private void DrawExpandedPanel(PublisherController? publisher, BeaconController? beacon, float scale)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        float pad = 8f * scale;
        float gap = 4f * scale;
        float panelW = Mathf.Min(BaseWindowWidth * scale, Screen.width - 8f);
        float innerW = Mathf.Max(40f, panelW - pad * 2f);
        float headerH = 30f * scale;
        float btnH = 30f * scale;
        float smallBtnH = 26f * scale;
        float hideW = 54f * scale;
        float hideH = 22f * scale;

        // Precompute exact lines and heights so the box always fits with zero clipping or overlap.
        if (publisher != null)
        {
            DrawPublisherPanel(publisher, now, scale, panelW, innerW, pad, gap, headerH, btnH, hideW, hideH);
        }
        else if (beacon != null)
        {
            DrawBeaconPanel(beacon, now, scale, panelW, innerW, pad, gap, headerH, btnH, smallBtnH, hideW, hideH);
        }
    }

    private void DrawPublisherPanel(
        PublisherController publisher,
        DateTimeOffset now,
        float scale,
        float panelW,
        float innerW,
        float pad,
        float gap,
        float headerH,
        float btnH,
        float hideW,
        float hideH)
    {
        BeaconState s = publisher.CurrentState;
        string code = s.HasValidRoomCode ? s.RoomCode : "------";
        double age = publisher.SecondsSinceLastPublish(now);
        string syncText = age >= 0 ? $"{publisher.LastSyncInfo} ({(int)age}s ago)" : publisher.LastSyncInfo;

        string line1 = "<b>Mode: PUBLISHER</b>";
        string line2 = $"Code: <b>{code}</b> | Status: {s.Status}";
        string line3 = $"Players: {s.Players}/{s.MaxPlayers} | Region: {SafeText(s.Region)}";
        string line4 = $"Map: {SafeText(s.Map)} | Sync: {syncText}";
        string? notice = string.IsNullOrEmpty(publisher.LastCopyNotice) ? null : $"<i>{publisher.LastCopyNotice}</i>";

        float h1 = MeasureLine(line1, innerW, _labelStyle!, scale);
        float h2 = MeasureLine(line2, innerW, _labelStyle!, scale);
        float h3 = MeasureLine(line3, innerW, _labelStyle!, scale);
        float h4 = MeasureLine(line4, innerW, _labelStyle!, scale);
        float hNotice = notice != null ? MeasureLine(notice, innerW, _labelStyle!, scale) + gap : 0f;

        float totalH = headerH + pad + h1 + gap + h2 + gap + h3 + gap + h4 + hNotice + gap * 1.5f + btnH + pad;
        ClampPosition(panelW, totalH);

        var hideRect = new Rect(_pos.x + panelW - pad - hideW, _pos.y + (headerH - hideH) * 0.5f, hideW, hideH);
        HandleDrag(panelW, totalH, headerH, hideRect);

        DrawPanelChrome(panelW, totalH, headerH, "LobbyBeacon v1.0.0", hideRect, pad);

        float x = _pos.x + pad;
        float y = _pos.y + headerH + pad;

        GUI.Label(new Rect(x, y, innerW, h1), line1, _labelStyle!); y += h1 + gap;
        GUI.Label(new Rect(x, y, innerW, h2), line2, _labelStyle!); y += h2 + gap;
        GUI.Label(new Rect(x, y, innerW, h3), line3, _labelStyle!); y += h3 + gap;
        GUI.Label(new Rect(x, y, innerW, h4), line4, _labelStyle!); y += h4;

        if (notice != null)
        {
            y += gap;
            GUI.Label(new Rect(x, y, innerW, hNotice - gap), notice, _labelStyle!);
            y += hNotice - gap;
        }

        y += gap * 1.5f;
        float halfW = (innerW - gap) * 0.5f;
        if (GUI.Button(new Rect(x, y, halfW, btnH), "Copy Invite", _btnNormalStyle!))
            publisher.CopyInviteToClipboard();
        if (GUI.Button(new Rect(x + halfW + gap, y, halfW, btnH), "Publish Now", _btnNormalStyle!))
            publisher.ForcePublish();
    }

    private void DrawBeaconPanel(
        BeaconController beacon,
        DateTimeOffset now,
        float scale,
        float panelW,
        float innerW,
        float pad,
        float gap,
        float headerH,
        float btnH,
        float smallBtnH,
        float hideW,
        float hideH)
    {
        BeaconState s = beacon.CurrentState;
        string effectiveStatus = s.GetEffectiveStatus(now, _config.StaleSeconds.Value, beacon.IsManualOverride);
        string code = s.HasValidRoomCode ? s.RoomCode : "------";
        string uptimeText = beacon.IsHostingBeaconLobby
            ? $"{FormatMmSs(beacon.LobbyUptimeSeconds)} / {FormatMmSs(beacon.MaxLobbySeconds)}"
            : "Not in lobby";
        double cd = beacon.NextChatCooldownSeconds;

        string lineMode = $"<b>Mode: BEACON</b>{(beacon.IsPaused ? " (PAUSED)" : "")}";
        string? warnText = beacon.IsRegionMismatch
            ? $"<b>REGION MISMATCH: Local={SafeText(beacon.LocalRegionName)} vs Host={SafeText(s.Region)}</b>"
            : null;
        string? chatWarnText = beacon.FreeChatBlockReason != null
            ? $"<b>{beacon.FreeChatBlockReason}</b>"
            : null;
        string line1 = $"Target: <b>{code}</b> | Status: {effectiveStatus}";
        string line2 = $"EHR Players: {s.Players}/{s.MaxPlayers} | Region: {SafeText(s.Region)}";
        string line3 = $"Sync: {beacon.GetSyncSourceDescription(now)} | HTTP: {beacon.HttpStatusLabel}";
        string line4 = $"Uptime: {uptimeText} | Chat CD: {cd:0.0}s (Q:{beacon.QueuedChatCount})";
        string chatTail = !string.IsNullOrEmpty(beacon.LastDisconnectSummary)
            ? $" | Last DC: {beacon.LastDisconnectSummary}"
            : !string.IsNullOrEmpty(beacon.LastChatSendSummary)
                ? $" | Last: {beacon.LastChatSendSummary}"
                : "";
        string line5 = $"Chat: {beacon.ChatStatusSummary}{chatTail}";

        float warnPad = 4f * scale;
        float hMode = MeasureLine(lineMode, innerW, _labelStyle!, scale);
        float hWarn = warnText != null ? MeasureLine(warnText, innerW - warnPad * 2f, _warnLabelStyle!, scale) + warnPad * 2f : 0f;
        float hChatWarn = chatWarnText != null ? MeasureLine(chatWarnText, innerW - warnPad * 2f, _warnLabelStyle!, scale) + warnPad * 2f : 0f;
        float h1 = MeasureLine(line1, innerW, _labelStyle!, scale);
        float h2 = MeasureLine(line2, innerW, _labelStyle!, scale);
        float h3 = MeasureLine(line3, innerW, _labelStyle!, scale);
        float h4 = MeasureLine(line4, innerW, _labelStyle!, scale);
        float h5 = MeasureLine(line5, innerW, _labelStyle!, scale);

        float totalH = headerH + pad + hMode + gap
            + (warnText != null ? hWarn + gap : 0f)
            + (chatWarnText != null ? hChatWarn + gap : 0f)
            + h1 + gap + h2 + gap + h3 + gap + h4 + gap + h5
            + gap * 1.5f + btnH + gap + smallBtnH + pad;

        ClampPosition(panelW, totalH);

        var hideRect = new Rect(_pos.x + panelW - pad - hideW, _pos.y + (headerH - hideH) * 0.5f, hideW, hideH);
        HandleDrag(panelW, totalH, headerH, hideRect);

        DrawPanelChrome(panelW, totalH, headerH, "LobbyBeacon v1.0.0", hideRect, pad);

        float x = _pos.x + pad;
        float y = _pos.y + headerH + pad;

        GUI.Label(new Rect(x, y, innerW, hMode), lineMode, _labelStyle!);
        y += hMode + gap;

        if (warnText != null)
        {
            var warnRect = new Rect(x, y, innerW, hWarn);
            GUI.Box(warnRect, string.Empty, _warnBgStyle!);
            GUI.Label(new Rect(x + warnPad, y + warnPad, innerW - warnPad * 2f, hWarn - warnPad * 2f), warnText, _warnLabelStyle!);
            y += hWarn + gap;
        }

        if (chatWarnText != null)
        {
            var chatWarnRect = new Rect(x, y, innerW, hChatWarn);
            GUI.Box(chatWarnRect, string.Empty, _warnBgStyle!);
            GUI.Label(new Rect(x + warnPad, y + warnPad, innerW - warnPad * 2f, hChatWarn - warnPad * 2f), chatWarnText, _warnLabelStyle!);
            y += hChatWarn + gap;
        }

        GUI.Label(new Rect(x, y, innerW, h1), line1, _labelStyle!); y += h1 + gap;
        GUI.Label(new Rect(x, y, innerW, h2), line2, _labelStyle!); y += h2 + gap;
        GUI.Label(new Rect(x, y, innerW, h3), line3, _labelStyle!); y += h3 + gap;
        GUI.Label(new Rect(x, y, innerW, h4), line4, _labelStyle!); y += h4 + gap;
        GUI.Label(new Rect(x, y, innerW, h5), line5, _labelStyle!); y += h5 + gap * 1.5f;

        float halfW = (innerW - gap) * 0.5f;
        if (GUI.Button(new Rect(x, y, halfW, btnH), beacon.IsPaused ? "Resume" : "Pause", beacon.IsPaused ? _btnActiveStyle! : _btnNormalStyle!))
            beacon.TogglePause();
        if (GUI.Button(new Rect(x + halfW + gap, y, halfW, btnH), "Send Now", _btnNormalStyle!))
            beacon.QueueImmediateAnnouncement();
        y += btnH + gap;

        float thirdW = (innerW - gap * 2f) / 3f;
        bool autoPub = _config.AutoMakePublic.Value;
        bool autoRot = _config.AutoRotateWhenFull.Value;
        bool autoRehost = _config.AutoRehostOnTimeout.Value;

        if (GUI.Button(new Rect(x, y, thirdW, smallBtnH), $"AutoPub:{OnOff(autoPub)}", autoPub ? _btnActiveStyle! : _btnNormalStyle!))
            _config.AutoMakePublic.Value = !autoPub;
        if (GUI.Button(new Rect(x + thirdW + gap, y, thirdW, smallBtnH), $"Rotate:{OnOff(autoRot)}", autoRot ? _btnActiveStyle! : _btnNormalStyle!))
            _config.AutoRotateWhenFull.Value = !autoRot;
        if (GUI.Button(new Rect(x + (thirdW + gap) * 2f, y, thirdW, smallBtnH), $"Rehost:{OnOff(autoRehost)}", autoRehost ? _btnActiveStyle! : _btnNormalStyle!))
            _config.AutoRehostOnTimeout.Value = !autoRehost;
    }

    private void DrawPanelChrome(float panelW, float totalH, float headerH, string title, Rect hideRect, float pad)
    {
        var panelRect = new Rect(_pos.x, _pos.y, panelW, totalH);
        var headerRect = new Rect(_pos.x, _pos.y, panelW, headerH);

        GUI.Box(panelRect, string.Empty, _windowBgStyle!);
        GUI.Box(headerRect, string.Empty, _headerBgStyle!);

        float titleW = Mathf.Max(20f, hideRect.x - (_pos.x + pad) - 4f);
        GUI.Label(new Rect(_pos.x + pad, _pos.y, titleW, headerH), title, _titleStyle!);

        if (GUI.Button(hideRect, "Hide", _btnHideStyle!))
        {
            _dragging = false;
            IsExpanded = false;
        }
    }

    private void HandleDrag(float panelW, float totalH, float headerH, Rect hideRect)
    {
        Event? e = Event.current;
        if (e == null)
            return;

        var headerRect = new Rect(_pos.x, _pos.y, panelW, headerH);

        switch (e.type)
        {
            case EventType.MouseDown:
                if (e.button == 0 && headerRect.Contains(e.mousePosition) && !hideRect.Contains(e.mousePosition))
                {
                    _dragging = true;
                    _dragOffset = e.mousePosition - _pos;
                    e.Use();
                }
                break;

            case EventType.MouseDrag:
                if (_dragging)
                {
                    _pos = e.mousePosition - _dragOffset;
                    ClampPosition(panelW, totalH);
                    e.Use();
                }
                break;

            case EventType.MouseUp:
                if (_dragging)
                {
                    _dragging = false;
                    e.Use();
                }
                break;
        }
    }

    private void ClampPosition(float width, float height)
    {
        float maxX = Mathf.Max(4f, Screen.width - width - 4f);
        float maxY = Mathf.Max(4f, Screen.height - height - 4f);
        _pos.x = Mathf.Clamp(_pos.x, 4f, maxX);
        _pos.y = Mathf.Clamp(_pos.y, 4f, maxY);
    }

    private float MeasureLine(string text, float width, GUIStyle style, float scale)
    {
        _measureContent ??= new GUIContent();
        _measureContent.text = text;
        float h = style.CalcHeight(_measureContent, width);
        float minH = 18f * scale;
        return h > minH ? h : minH;
    }

    private void EnsureStyles(float scale)
    {
        bool stylesMissing = !_stylesBuilt || _windowBgStyle == null || _windowBgStyle.normal.background == null;
        if (!stylesMissing && Mathf.Abs(_lastScale - scale) <= 0.02f)
            return;

        Font? activeFont = _resolvedFont != null
            ? _resolvedFont
            : ResolveFont(Mathf.Max(12, Mathf.RoundToInt(13f * scale)));

        _lastScale = scale;
        _resolvedFont = activeFont;
        _stylesBuilt = true;

        int bodyFont = Mathf.Max(11, Mathf.RoundToInt(12.5f * scale));
        int titleFont = Mathf.Max(12, Mathf.RoundToInt(13.5f * scale));
        int btnFont = Mathf.Max(11, Mathf.RoundToInt(12f * scale));

        _windowBgStyle = MakeBoxStyle(
            new Color(0.07f, 0.09f, 0.14f, 0.92f),
            new Color(0.32f, 0.44f, 0.62f, 0.95f),
            radius: 6);

        _headerBgStyle = MakeBoxStyle(
            new Color(0.12f, 0.18f, 0.28f, 0.96f),
            new Color(0.36f, 0.50f, 0.70f, 0.95f),
            radius: 6);

        _warnBgStyle = MakeBoxStyle(
            new Color(0.45f, 0.08f, 0.10f, 0.95f),
            new Color(0.95f, 0.35f, 0.35f, 0.98f),
            radius: 4);

        _titleStyle = new GUIStyle
        {
            font = activeFont,
            fontSize = titleFont,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleLeft,
            richText = false,
            wordWrap = false,
            clipping = TextClipping.Clip,
            normal = { textColor = new Color(0.84f, 0.93f, 1.0f, 1.0f) }
        };

        _labelStyle = new GUIStyle
        {
            font = activeFont,
            fontSize = bodyFont,
            fontStyle = FontStyle.Normal,
            alignment = TextAnchor.UpperLeft,
            richText = true,
            wordWrap = true,
            clipping = TextClipping.Overflow,
            normal = { textColor = new Color(0.93f, 0.96f, 1.0f, 1.0f) }
        };

        _warnLabelStyle = new GUIStyle
        {
            font = activeFont,
            fontSize = bodyFont,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.UpperLeft,
            richText = true,
            wordWrap = true,
            clipping = TextClipping.Overflow,
            normal = { textColor = new Color(1.0f, 0.88f, 0.88f, 1.0f) }
        };

        _btnNormalStyle = MakeButtonStyle(
            activeFont,
            btnFont,
            new Color(0.16f, 0.22f, 0.34f, 0.98f),
            new Color(0.24f, 0.33f, 0.50f, 0.98f),
            new Color(0.10f, 0.15f, 0.24f, 0.98f),
            new Color(0.38f, 0.50f, 0.68f, 0.95f));

        _btnActiveStyle = MakeButtonStyle(
            activeFont,
            btnFont,
            new Color(0.11f, 0.42f, 0.28f, 0.98f),
            new Color(0.16f, 0.54f, 0.37f, 0.98f),
            new Color(0.08f, 0.30f, 0.20f, 0.98f),
            new Color(0.34f, 0.78f, 0.56f, 0.95f));

        _btnHideStyle = MakeButtonStyle(
            activeFont,
            Mathf.Max(10, btnFont - 1),
            new Color(0.22f, 0.27f, 0.38f, 0.98f),
            new Color(0.32f, 0.39f, 0.52f, 0.98f),
            new Color(0.14f, 0.18f, 0.26f, 0.98f),
            new Color(0.45f, 0.56f, 0.72f, 0.95f));

        _pillNormalStyle = MakeButtonStyle(
            activeFont,
            btnFont,
            new Color(0.10f, 0.15f, 0.24f, 0.94f),
            new Color(0.18f, 0.26f, 0.40f, 0.96f),
            new Color(0.07f, 0.11f, 0.18f, 0.96f),
            new Color(0.38f, 0.54f, 0.78f, 0.95f));

        _pillWarnStyle = MakeButtonStyle(
            activeFont,
            btnFont,
            new Color(0.76f, 0.16f, 0.16f, 0.96f),
            new Color(0.88f, 0.24f, 0.24f, 0.98f),
            new Color(0.55f, 0.10f, 0.10f, 0.98f),
            new Color(1.0f, 0.60f, 0.60f, 0.98f));

        if (!_loggedInit)
        {
            _loggedInit = true;
            _logInfo?.Invoke(
                $"Overlay initialized: {Screen.width}x{Screen.height} (dpi={Screen.dpi:0}), scale={scale:0.00}, font={activeFont?.name ?? "<skin-default>"}");
        }
    }

    private static Font? ResolveFont(int fontSize)
    {
        try
        {
            Font? skinFont = GUI.skin?.font;
            if (skinFont != null)
                return skinFont;
        }
        catch
        {
            // Fall through to explicit font loading.
        }

        Font? builtin = TryLoadBuiltinFont("LegacyRuntime.ttf") ?? TryLoadBuiltinFont("Arial.ttf");
        if (builtin != null)
            return builtin;

        try
        {
            string[] candidates = OperatingSystem.IsAndroid()
                ? new[] { "Roboto", "Droid Sans", "sans-serif", "MiSans" }
                : new[] { "Arial", "Segoe UI", "DejaVu Sans", "Liberation Sans" };
            Font? osFont = Font.CreateDynamicFontFromOSFont(candidates, fontSize);
            if (osFont != null)
            {
                osFont.hideFlags = HideFlags.HideAndDontSave;
                return osFont;
            }
        }
        catch
        {
            // Fall through to Font.GetDefault().
        }

        try
        {
            return Font.GetDefault();
        }
        catch
        {
            return null;
        }
    }

    private static Font? TryLoadBuiltinFont(string resourceName)
    {
        try
        {
            return Resources.GetBuiltinResource<Font>(resourceName);
        }
        catch
        {
            return null;
        }
    }

    private static GUIStyle MakeBoxStyle(Color fill, Color border, int radius)
    {
        var style = new GUIStyle();
        style.border = MakeRectOffset(8, 8, 8, 8);
        style.normal.background = CreateRoundedTexture(24, radius, fill, border);
        return style;
    }

    private static GUIStyle MakeButtonStyle(
        Font? font,
        int fontSize,
        Color normal,
        Color hover,
        Color active,
        Color border)
    {
        var style = new GUIStyle
        {
            font = font,
            fontSize = fontSize,
            fontStyle = FontStyle.Bold,
            alignment = TextAnchor.MiddleCenter,
            wordWrap = false,
            richText = false,
            clipping = TextClipping.Clip
        };
        style.border = MakeRectOffset(6, 6, 6, 6);
        style.padding = MakeRectOffset(4, 4, 2, 2);
        style.normal.background = CreateRoundedTexture(20, 5, normal, border);
        style.normal.textColor = Color.white;
        style.hover.background = CreateRoundedTexture(20, 5, hover, border);
        style.hover.textColor = Color.white;
        style.active.background = CreateRoundedTexture(20, 5, active, border);
        style.active.textColor = new Color(0.9f, 0.95f, 1f, 1f);
        return style;
    }

    private static RectOffset MakeRectOffset(int left, int right, int top, int bottom)
    {
        var offset = new RectOffset();
        offset.left = left;
        offset.right = right;
        offset.top = top;
        offset.bottom = bottom;
        return offset;
    }

    private static Texture2D CreateRoundedTexture(int size, int radius, Color fill, Color border)
    {
        var tex = new Texture2D(size, size, TextureFormat.ARGB32, false);
        tex.filterMode = FilterMode.Bilinear;
        radius = Mathf.Clamp(radius, 0, size / 2);

        for (int py = 0; py < size; py++)
        {
            for (int px = 0; px < size; px++)
            {
                float distToEdge = DistanceInsideRoundedBox(px + 0.5f, py + 0.5f, size, size, radius);
                Color c;
                if (distToEdge < 0f)
                {
                    c = Color.clear;
                }
                else if (distToEdge < 1.35f)
                {
                    float alpha = Mathf.Clamp01(distToEdge);
                    c = new Color(border.r, border.g, border.b, border.a * alpha);
                }
                else
                {
                    c = fill;
                }

                tex.SetPixel(px, py, c);
            }
        }

        tex.Apply();
        tex.hideFlags = HideFlags.HideAndDontSave;
        return tex;
    }

    private static float DistanceInsideRoundedBox(float x, float y, float w, float h, float r)
    {
        float halfW = w * 0.5f;
        float halfH = h * 0.5f;
        float qx = Mathf.Abs(x - halfW) - (halfW - r);
        float qy = Mathf.Abs(y - halfH) - (halfH - r);

        float outside = Mathf.Sqrt(Mathf.Max(qx, 0f) * Mathf.Max(qx, 0f) + Mathf.Max(qy, 0f) * Mathf.Max(qy, 0f));
        float inside = Mathf.Min(Mathf.Max(qx, qy), 0f);
        float sdf = outside + inside - r;
        return -sdf;
    }

    private static float ComputeUiScale()
    {
        float refHeight = OperatingSystem.IsAndroid() ? 580f : 900f;
        float scale = Mathf.Clamp(Screen.height / refHeight, 0.75f, 2.2f);
        float maxScaleByWidth = (Screen.width * 0.88f) / BaseWindowWidth;
        if (maxScaleByWidth < scale)
            scale = Mathf.Max(0.6f, maxScaleByWidth);
        return scale;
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
