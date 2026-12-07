using AmongUs.Data;
using AmongUs.GameOptions;
using InnerNet;
using LobbyBeacon.Config;
using LobbyBeacon.Core;
using LobbyBeacon.Sync;

namespace LobbyBeacon.Modes;

public sealed class BeaconController : IDisposable
{
    private const double FilePollIntervalSeconds = 1.5;
    private const double ChatStatusPollIntervalSeconds = 0.5;
    private const double AutoPublicDelaySeconds = 2.5;
    private const double MaxLobbyLifetimeSeconds = 600.0;
    private const double RotateKickDelayAfterNoticeSeconds = 1.5;
    private const double RotateKickMaxWaitSeconds = 5.0;
    private const string RotateNoticeMessage = "Rotating lobby slots so new players can see the modded code. Thank you!";

    private readonly BeaconConfig _config;
    private readonly Action<string> _logInfo;
    private readonly Action<string> _logError;
    private readonly Action _toggleHudCallback;

    private readonly ChatRateLimiter _chatLimiter;
    private readonly JoinBurstDebouncer _joinDebouncer;
    private readonly SlotRotationPlanner _slotRotator = new();
    private readonly RehostBackoffPlanner _rehostPlanner = new();
    private readonly EmbeddedHttpServer _httpServer;

    private DateTime _lastFileWriteUtc = DateTime.MinValue;
    private DateTimeOffset _nextFilePollUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextChatStatusPollUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? _autoPublicDueUtc;
    private DateTimeOffset _lobbyStartedUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastReminderUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastRotateNoticeUtc = DateTimeOffset.MinValue;

    private int? _pendingRotateKickClientId;
    private DateTimeOffset? _pendingRotateKickDueUtc;
    private bool _waitingForRotateNoticeSend;

    private bool _autoPublicAttemptedThisLobby;
    private bool _loggedFreeChatBlockThisLobby;
    private bool _wasActiveHostLobby;
    private string _lastAnnouncedCode = "";
    private string _syncSource = "None";
    private DateTimeOffset _lastSyncReceivedUtc = DateTimeOffset.MinValue;
    private FreeChatCheckResult _lastFreeChatCheck = new(true, "Checking...", null);

    public BeaconController(
        BeaconConfig config,
        Action<string> logInfo,
        Action<string> logError,
        Action toggleHudCallback)
    {
        _config = config;
        _logInfo = logInfo;
        _logError = logError;
        _toggleHudCallback = toggleHudCallback;

        _chatLimiter = new ChatRateLimiter(config.EffectiveMinChatIntervalSeconds);
        _joinDebouncer = new JoinBurstDebouncer(config.JoinGreetingDelaySeconds.Value);
        _httpServer = new EmbeddedHttpServer(
            config.Token.Value,
            logInfo,
            logError,
            allowLan: config.AllowLanHttp.Value);

        CurrentState = new BeaconState
        {
            ModName = config.ModName.Value,
            Status = BeaconStatus.Closed
        };

        if (config.HttpListenPort.Value > 0)
            _httpServer.Start(config.HttpListenPort.Value);
    }

    public BeaconState CurrentState { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsManualOverride { get; private set; }
    public bool IsHttpListening => _httpServer.IsListening;
    public int HttpListenPort => _httpServer.Port;
    public string HttpStatusLabel =>
        !_httpServer.IsListening
            ? "Off"
            : _httpServer.IsLoopbackOnly
                ? $"127.0.0.1:{_httpServer.Port}"
                : $"*:{_httpServer.Port}";

    public bool IsHostingBeaconLobby =>
        AmongUsClient.Instance != null
        && AmongUsClient.Instance.AmHost
        && AmongUsClient.Instance.NetworkMode == NetworkModes.OnlineGame
        && LobbyBehaviour.Instance != null;

    public string LocalRegionName => ServerManager.Instance?.CurrentRegion?.Name ?? "";

    public bool IsRegionMismatch =>
        IsHostingBeaconLobby && RegionHelper.IsMismatch(LocalRegionName, CurrentState.Region);

    public double LobbyUptimeSeconds =>
        IsHostingBeaconLobby && _lobbyStartedUtc != DateTimeOffset.MinValue
            ? Math.Max(0, (DateTimeOffset.UtcNow - _lobbyStartedUtc).TotalSeconds)
            : 0;

    public double MaxLobbySeconds => MaxLobbyLifetimeSeconds;

    public double NextChatCooldownSeconds =>
        _chatLimiter.RemainingCooldownSeconds(DateTimeOffset.UtcNow);

    public int QueuedChatCount => _chatLimiter.PendingCount;
    public string ChatStatusSummary => _lastFreeChatCheck.ShortStatus;
    public string? FreeChatBlockReason => _lastFreeChatCheck.BlockReason;
    public string LastChatSendSummary { get; private set; } = "";
    public string LastDisconnectSummary { get; private set; } = "";

    public string GetSyncSourceDescription(DateTimeOffset nowUtc)
    {
        if (IsManualOverride)
            return "Manual";
        if (_lastSyncReceivedUtc == DateTimeOffset.MinValue)
            return "Waiting";
        int age = Math.Max(0, (int)(nowUtc - _lastSyncReceivedUtc).TotalSeconds);
        return $"{_syncSource} {age}s ago";
    }

    public void OnLobbyStart()
    {
        if (!IsHostingBeaconLobby)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        _wasActiveHostLobby = true;
        _lobbyStartedUtc = now;
        _lastReminderUtc = now;
        _autoPublicAttemptedThisLobby = false;
        _loggedFreeChatBlockThisLobby = false;
        _autoPublicDueUtc = _config.AutoMakePublic.Value ? now.AddSeconds(AutoPublicDelaySeconds) : null;
        _joinDebouncer.Cancel();
        _slotRotator.Clear();
        ClearPendingRotateKick();
        _rehostPlanner.Reset();
        _chatLimiter.Clear();
        LastChatSendSummary = "";
        LastDisconnectSummary = "";

        FreeChatCheckResult chatCheck = RefreshFreeChatStatus();
        _logInfo($"Beacon lobby started as online vanilla host (chat={chatCheck.ShortStatus}).");
        if (!chatCheck.CanSendFreeChat && !string.IsNullOrEmpty(chatCheck.BlockReason))
        {
            _loggedFreeChatBlockThisLobby = true;
            _logError(chatCheck.BlockReason);
        }
    }

    public void OnPlayerJoined(ClientData? client)
    {
        if (!IsHostingBeaconLobby || client == null)
            return;

        var auClient = AmongUsClient.Instance;
        if (auClient != null && client.Id == auClient.ClientId)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        _slotRotator.RecordJoin(client.Id, now);
        _joinDebouncer.NotifyJoin(now);
    }

    public void OnPlayerLeft(ClientData? client)
    {
        if (client == null)
            return;

        _slotRotator.RecordLeave(client.Id);
        if (_pendingRotateKickClientId == client.Id)
            ClearPendingRotateKick();
    }

    public void OnDisconnected(DisconnectReasons reason = DisconnectReasons.Unknown, string? customReason = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _autoPublicDueUtc = null;
        _joinDebouncer.Cancel();
        _slotRotator.Clear();
        ClearPendingRotateKick();
        _chatLimiter.Clear();

        bool wasHostingOrRetrying = _wasActiveHostLobby || _rehostPlanner.IsAttemptInFlight;
        _wasActiveHostLobby = false;

        if (wasHostingOrRetrying)
        {
            string trimmedCustom = string.IsNullOrWhiteSpace(customReason) ? "" : customReason.Trim();
            LastDisconnectSummary = string.IsNullOrEmpty(trimmedCustom)
                ? reason.ToString()
                : $"{reason} ({trimmedCustom})";
            _logInfo($"Beacon disconnected (reason={LastDisconnectSummary}, chat={_lastFreeChatCheck.ShortStatus}).");
        }

        if (!wasHostingOrRetrying || !_config.AutoRehostOnTimeout.Value)
        {
            _rehostPlanner.CancelPending();
            return;
        }

        if (!RehostPolicy.ShouldAutoRehost((int)reason))
        {
            _rehostPlanner.Reset();
            _logInfo($"Beacon disconnected ({reason}); skipping auto-rehost.");
            return;
        }

        if (_rehostPlanner.NotifyAttemptFailed(now))
            _logInfo($"Beacon disconnected ({reason}); scheduled auto-rehost attempt {_rehostPlanner.ConsecutiveRetries}/{RehostBackoffPlanner.MaxConsecutiveRetries}.");
        else
            _logError($"Auto-rehost reached max consecutive retries ({RehostBackoffPlanner.MaxConsecutiveRetries}); stopping.");
    }

    public void TogglePause()
    {
        IsPaused = !IsPaused;
        if (IsPaused)
            _chatLimiter.Clear();
    }

    public void QueueImmediateAnnouncement()
    {
        if (!IsHostingBeaconLobby)
            return;

        FreeChatCheckResult chatCheck = RefreshFreeChatStatus();
        if (!chatCheck.CanSendFreeChat)
        {
            LastChatSendSummary = "Blocked";
            _logError($"Send Now blocked to prevent server kick: {chatCheck.BlockReason}");
            ShowLocalChat(chatCheck.BlockReason ?? "Free Chat is disabled.");
            return;
        }

        string msg = BuildFormattedMessage(DateTimeOffset.UtcNow);
        _chatLimiter.Enqueue(msg);
    }

    public bool TryHandleChatCommand(string? rawText)
    {
        if (!CommandParser.IsBeaconCommand(rawText))
            return false;

        ParsedBeaconCommand parsed = CommandParser.Parse(rawText);
        DateTimeOffset now = DateTimeOffset.UtcNow;

        switch (parsed.Kind)
        {
            case BeaconCommandKind.SetCode:
                IsManualOverride = true;
                CurrentState = CurrentState with
                {
                    RoomCode = parsed.Argument!,
                    Status = CurrentState.Status == BeaconStatus.Closed ? BeaconStatus.InLobby : CurrentState.Status,
                    UpdatedUtc = now
                };
                _syncSource = "Manual";
                _lastSyncReceivedUtc = now;
                ShowLocalChat($"Locked code to {parsed.Argument} ({CurrentState.Status}).");
                if (!IsPaused && HasRemotePlayers())
                    QueueImmediateAnnouncement();
                break;

            case BeaconCommandKind.SetAuto:
                IsManualOverride = false;
                _lastFileWriteUtc = DateTime.MinValue;
                CurrentState = CurrentState with { UpdatedUtc = default, Seq = 0 };
                ShowLocalChat("Returned to automatic file/HTTP sync.");
                break;

            case BeaconCommandKind.SetStatus:
                IsManualOverride = true;
                CurrentState = CurrentState with
                {
                    Status = parsed.Argument!,
                    UpdatedUtc = now
                };
                ShowLocalChat($"Manual status set to {CurrentState.Status}.");
                break;

            case BeaconCommandKind.Pause:
                IsPaused = true;
                _chatLimiter.Clear();
                ShowLocalChat("Automated announcements paused.");
                break;

            case BeaconCommandKind.Resume:
                IsPaused = false;
                ShowLocalChat("Automated announcements resumed.");
                break;

            case BeaconCommandKind.SendNow:
                if (!IsHostingBeaconLobby)
                    ShowLocalChat("Must be online lobby host to broadcast.");
                else
                {
                    QueueImmediateAnnouncement();
                    ShowLocalChat("Queued immediate announcement.");
                }
                break;

            case BeaconCommandKind.Info:
            {
                string code = CurrentState.HasValidRoomCode ? CurrentState.RoomCode : "------";
                string status = CurrentState.GetEffectiveStatus(now, _config.StaleSeconds.Value, IsManualOverride);
                ShowLocalChat($"Code={code} Status={status} Sync={GetSyncSourceDescription(now)} Paused={IsPaused}");
                break;
            }

            case BeaconCommandKind.ToggleHud:
                _toggleHudCallback();
                break;

            case BeaconCommandKind.Invalid:
                ShowLocalChat(parsed.Error ?? "Invalid command.");
                break;
        }

        return true;
    }

    public void Tick(DateTimeOffset nowUtc)
    {
        _chatLimiter.UpdateMinInterval(_config.EffectiveMinChatIntervalSeconds);
        _joinDebouncer.UpdateDelay(_config.JoinGreetingDelaySeconds.Value);

        if (nowUtc >= _nextChatStatusPollUtc)
        {
            _nextChatStatusPollUtc = nowUtc.AddSeconds(ChatStatusPollIntervalSeconds);
            RefreshFreeChatStatus();
        }

        DrainSyncInputs(nowUtc);

        if (!IsHostingBeaconLobby)
        {
            HandleRehostLoop(nowUtc);
            return;
        }

        HandleAutoPublic(nowUtc);
        HandleAnnouncements(nowUtc);
        HandleSlotRotation(nowUtc);
        DrainChatQueue(nowUtc);
    }

    private void HandleRehostLoop(DateTimeOffset nowUtc)
    {
        if (!_config.AutoRehostOnTimeout.Value)
        {
            if (_rehostPlanner.IsPending || _rehostPlanner.IsAttemptInFlight)
                _rehostPlanner.CancelPending();
            return;
        }

        if (_rehostPlanner.IsAttemptTimedOut(nowUtc))
        {
            if (_rehostPlanner.NotifyAttemptFailed(nowUtc))
                _logInfo($"Auto-rehost attempt timed out; scheduled retry {_rehostPlanner.ConsecutiveRetries}/{RehostBackoffPlanner.MaxConsecutiveRetries}.");
            else
                _logError($"Auto-rehost reached max consecutive retries ({RehostBackoffPlanner.MaxConsecutiveRetries}); stopping.");
            return;
        }

        if (_rehostPlanner.PollDue(nowUtc))
            TryTriggerRehost(nowUtc);
    }

    private void DrainSyncInputs(DateTimeOffset nowUtc)
    {
        if (!IsManualOverride && _config.EnableSharedFile.Value && nowUtc >= _nextFilePollUtc)
        {
            _nextFilePollUtc = nowUtc.AddSeconds(FilePollIntervalSeconds);
            if (FileStateTransport.TryPollIfChanged(_config.StateFilePath.Value, ref _lastFileWriteUtc, out var fileState) && fileState is not null)
                ApplySyncedState(fileState, "File", nowUtc);
        }

        while (_httpServer.TryDequeue(out var httpState))
        {
            if (!IsManualOverride && httpState is not null)
                ApplySyncedState(httpState, "HTTP", nowUtc);
        }
    }

    private void ApplySyncedState(BeaconState incoming, string source, DateTimeOffset nowUtc)
    {
        if (!BeaconState.ShouldAcceptIncoming(CurrentState, incoming))
            return;

        string prevCode = CurrentState.RoomCode;
        CurrentState = incoming;
        _syncSource = source;
        _lastSyncReceivedUtc = nowUtc;

        if (!IsPaused
            && IsHostingBeaconLobby
            && incoming.HasValidRoomCode
            && !string.Equals(prevCode, incoming.RoomCode, StringComparison.Ordinal)
            && !string.Equals(_lastAnnouncedCode, incoming.RoomCode, StringComparison.Ordinal)
            && HasRemotePlayers())
        {
            _lastAnnouncedCode = incoming.RoomCode;
            _lastReminderUtc = nowUtc;
            QueueImmediateAnnouncement();
        }
    }

    private void HandleAutoPublic(DateTimeOffset nowUtc)
    {
        if (_autoPublicAttemptedThisLobby)
            return;

        if (!_config.AutoMakePublic.Value)
        {
            _autoPublicDueUtc = null;
            return;
        }

        if (!_autoPublicDueUtc.HasValue)
        {
            DateTimeOffset earliest = _lobbyStartedUtc != DateTimeOffset.MinValue
                ? _lobbyStartedUtc.AddSeconds(AutoPublicDelaySeconds)
                : nowUtc;
            _autoPublicDueUtc = earliest > nowUtc ? earliest : nowUtc;
        }

        if (nowUtc < _autoPublicDueUtc.Value)
            return;

        _autoPublicDueUtc = null;
        _autoPublicAttemptedThisLobby = true;

        var client = AmongUsClient.Instance;
        if (client != null && !client.IsGamePublic)
        {
            client.ChangeGamePublic(true);
            _logInfo("Marked beacon lobby public via ChangeGamePublic(true).");
        }
    }

    private void HandleAnnouncements(DateTimeOffset nowUtc)
    {
        if (IsPaused || !_lastFreeChatCheck.CanSendFreeChat)
            return;

        if (!HasRemotePlayers())
        {
            _joinDebouncer.Cancel();
            return;
        }

        if (_joinDebouncer.PollDue(nowUtc))
        {
            _lastReminderUtc = nowUtc;
            if (CurrentState.HasValidRoomCode)
                _lastAnnouncedCode = CurrentState.RoomCode;
            _chatLimiter.Enqueue(BuildFormattedMessage(nowUtc));
            return;
        }

        double reminderSeconds = Math.Max(5.0, _config.ReminderIntervalSeconds.Value);
        double sinceReminder = (nowUtc - _lastReminderUtc).TotalSeconds;
        double sinceLastSend = _chatLimiter.LastSentUtc == DateTimeOffset.MinValue
            ? double.MaxValue
            : (nowUtc - _chatLimiter.LastSentUtc).TotalSeconds;

        if (sinceReminder >= reminderSeconds && sinceLastSend >= reminderSeconds)
        {
            _lastReminderUtc = nowUtc;
            _chatLimiter.Enqueue(BuildFormattedMessage(nowUtc));
        }
    }

    private void HandleSlotRotation(DateTimeOffset nowUtc)
    {
        if (!_config.AutoRotateWhenFull.Value)
        {
            ClearPendingRotateKick();
            return;
        }

        var client = AmongUsClient.Instance;
        if (client == null || PlayerControl.AllPlayerControls == null)
            return;

        if (_pendingRotateKickClientId.HasValue)
        {
            int pendingId = _pendingRotateKickClientId.Value;
            if (!IsClientConnected(client, pendingId))
            {
                _slotRotator.RecordLeave(pendingId);
                ClearPendingRotateKick();
                return;
            }

            if (_pendingRotateKickDueUtc.HasValue && nowUtc >= _pendingRotateKickDueUtc.Value)
            {
                ExecuteRotateKick(client, pendingId);
            }
            return;
        }

        _slotRotator.PruneMissing(id => IsClientConnected(client, id));

        int maxPlayers = 15;
        try
        {
            if (GameOptionsManager.Instance?.CurrentGameOptions != null)
                maxPlayers = Math.Max(2, GameOptionsManager.Instance.CurrentGameOptions.MaxPlayers);
        }
        catch
        {
            // Keep default maxPlayers.
        }

        int totalPlayers = PlayerControl.AllPlayerControls.Count;
        int? targetId = _slotRotator.SelectRotationTarget(
            totalPlayers,
            maxPlayers,
            _config.RotateGraceSeconds.Value,
            nowUtc);

        if (!targetId.HasValue)
            return;

        bool shouldSendNotice = !IsPaused && (nowUtc - _lastRotateNoticeUtc).TotalSeconds >= 20.0;
        if (shouldSendNotice)
        {
            _lastRotateNoticeUtc = nowUtc;
            _chatLimiter.Enqueue(RotateNoticeMessage);
            _pendingRotateKickClientId = targetId.Value;
            _waitingForRotateNoticeSend = true;
            _pendingRotateKickDueUtc = nowUtc.AddSeconds(RotateKickMaxWaitSeconds);
            return;
        }

        ExecuteRotateKick(client, targetId.Value);
    }

    private void ExecuteRotateKick(AmongUsClient client, int targetId)
    {
        ClearPendingRotateKick();
        _slotRotator.RecordLeave(targetId);
        if (!IsClientConnected(client, targetId))
            return;

        client.KickPlayer(targetId, false);
        _logInfo($"Rotated out oldest remote clientId={targetId} (never banned).");
    }

    private void ClearPendingRotateKick()
    {
        _pendingRotateKickClientId = null;
        _pendingRotateKickDueUtc = null;
        _waitingForRotateNoticeSend = false;
    }

    private static bool IsClientConnected(AmongUsClient client, int clientId)
    {
        var list = client.allClients;
        if (list == null)
            return false;

        for (int i = 0; i < list.Count; i++)
        {
            var entry = list[i];
            if (entry != null && entry.Id == clientId)
                return true;
        }
        return false;
    }

    private void DrainChatQueue(DateTimeOffset nowUtc)
    {
        var local = PlayerControl.LocalPlayer;
        if (local == null)
            return;

        if (_chatLimiter.PendingCount == 0)
            return;

        FreeChatCheckResult chatCheck = RefreshFreeChatStatus();
        if (!chatCheck.CanSendFreeChat)
        {
            _chatLimiter.Clear();
            LastChatSendSummary = "Blocked";
            if (!_loggedFreeChatBlockThisLobby)
            {
                _loggedFreeChatBlockThisLobby = true;
                _logError($"Skipped RpcSendChat to prevent server kick: {chatCheck.BlockReason}");
            }
            return;
        }

        if (_chatLimiter.TryDequeue(nowUtc, out string msg))
        {
            if (CurrentState.HasValidRoomCode)
                _lastAnnouncedCode = CurrentState.RoomCode;

            bool sent = local.RpcSendChat(msg);
            LastChatSendSummary = sent ? "Sent OK" : "Rpc=False";
            _logInfo($"Beacon RpcSendChat (ok={sent}, len={msg.Length}, chat={chatCheck.ShortStatus}): {msg}");

            if (_waitingForRotateNoticeSend && string.Equals(msg, RotateNoticeMessage, StringComparison.Ordinal))
            {
                _waitingForRotateNoticeSend = false;
                _pendingRotateKickDueUtc = nowUtc.AddSeconds(RotateKickDelayAfterNoticeSeconds);
            }
        }
    }

    private FreeChatCheckResult RefreshFreeChatStatus()
    {
        bool? accountFreeChatAllowed = null;
        int? settingsChatMode = null;
        int? serverChatMode = null;

        try
        {
            if (DestroyableSingleton<EOSManager>.InstanceExists && DestroyableSingleton<EOSManager>.Instance != null)
            {
                var eos = DestroyableSingleton<EOSManager>.Instance;
                if (eos.HasFinishedLoginFlow())
                    accountFreeChatAllowed = eos.IsFreechatAllowed();
            }
        }
        catch
        {
            // Keep null if EOSManager is unavailable.
        }

        try
        {
            var multiplayer = DataManager.Settings?.Multiplayer;
            if (multiplayer != null)
                settingsChatMode = (int)multiplayer.ChatMode;
        }
        catch
        {
            // Keep null if settings are unavailable.
        }

        try
        {
            var client = AmongUsClient.Instance;
            if (client != null)
                serverChatMode = client.LastServerChatMode;
        }
        catch
        {
            // Keep null if client is unavailable.
        }

        _lastFreeChatCheck = FreeChatGuard.Evaluate(accountFreeChatAllowed, settingsChatMode, serverChatMode);
        return _lastFreeChatCheck;
    }

    private void TryTriggerRehost(DateTimeOffset nowUtc)
    {
        try
        {
            if (AmongUsClient.Instance != null && AmongUsClient.Instance.AmConnected)
            {
                _rehostPlanner.CancelPending();
                return;
            }

            var ps = PSManager.Instance;
            if (ps == null)
            {
                ScheduleNextRetryAfterFailure(nowUtc, "PSManager.Instance was null");
                return;
            }

            GameModes mode = GameModes.Normal;
            try
            {
                if (GameOptionsManager.Instance?.CurrentGameOptions != null)
                    mode = GameOptionsManager.Instance.CurrentGameOptions.GameMode;
            }
            catch
            {
                mode = GameModes.Normal;
            }

            _logInfo($"Auto-rehosting vanilla beacon lobby (attempt {_rehostPlanner.ConsecutiveRetries}/{RehostBackoffPlanner.MaxConsecutiveRetries})...");
            ps.CreateGame(mode);
        }
        catch (Exception ex)
        {
            ScheduleNextRetryAfterFailure(nowUtc, ex.Message);
        }
    }

    private void ScheduleNextRetryAfterFailure(DateTimeOffset nowUtc, string reason)
    {
        if (_rehostPlanner.NotifyAttemptFailed(nowUtc))
            _logError($"Auto-rehost failed ({reason}); scheduled retry {_rehostPlanner.ConsecutiveRetries}/{RehostBackoffPlanner.MaxConsecutiveRetries}.");
        else
            _logError($"Auto-rehost failed ({reason}) and reached max consecutive retries ({RehostBackoffPlanner.MaxConsecutiveRetries}); stopping.");
    }

    private string BuildFormattedMessage(DateTimeOffset nowUtc) =>
        TemplateFormatter.FormatAnnouncement(
            CurrentState,
            nowUtc,
            _config.StaleSeconds.Value,
            IsManualOverride,
            _config.TemplateOpen.Value,
            _config.TemplateInGame.Value,
            _config.TemplateClosed.Value);

    private static bool HasRemotePlayers()
    {
        var all = PlayerControl.AllPlayerControls;
        if (all != null && all.Count > 1)
            return true;

        var client = AmongUsClient.Instance;
        return client?.allClients != null && client.allClients.Count > 1;
    }

    private static void ShowLocalChat(string message)
    {
        var chat = HudManager.InstanceExists ? HudManager.Instance.Chat : null;
        var local = PlayerControl.LocalPlayer;
        if (chat != null && local != null)
            chat.AddChat(local, $"[LobbyBeacon] {message}", false);
    }

    public void Dispose() => _httpServer.Dispose();
}
