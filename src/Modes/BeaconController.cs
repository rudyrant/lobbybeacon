using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using AmongUs.Data;
using AmongUs.GameOptions;
using InnerNet;
using LobbyBeacon.Config;
using LobbyBeacon.Core;
using LobbyBeacon.Sync;
using UnityEngine.SceneManagement;

namespace LobbyBeacon.Modes;

public sealed class BeaconController : IDisposable
{
    private const double FilePollIntervalSeconds = 1.5;
    private const double ChatStatusPollIntervalSeconds = 0.5;
    private const double StatusRefreshIntervalSeconds = 1;
    private const double StatusFileWriteIntervalSeconds = 2;
    private const double AutoPublicDelaySeconds = 2.5;
    private const double HostRenameIntervalSeconds = 5;
    private const double HostRenameDisconnectWindowSeconds = 15;
    private const double AdaptiveMapSyncIntervalSeconds = 3;
    private const int MaxLobbyLifetimeSeconds = 600;

    private static readonly JsonSerializerOptions ConfigResponseOptions = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly BeaconConfig _config;
    private readonly Action<string> _logInfo;
    private readonly Action<string> _logError;
    private readonly Action<string> _logWarning;
    private readonly Action _toggleHudCallback;

    private readonly ChatRateLimiter _chatLimiter;
    private readonly JoinBurstDebouncer _joinDebouncer;
    private readonly SlotRotationPlanner _slotRotator = new();
    private readonly LobbyHostingPlanner _hostingPlanner = new();
    private readonly SpamModerationPolicy _spamPolicy = new();
    private readonly BeaconConversionPlanner _conversionPlanner = new();
    private readonly ConcurrentQueue<BeaconConfigUpdateRequest> _configUpdates = new();
    private readonly LobbyTimerResetPlanner _timerReset = new();
    private readonly EmbeddedHttpServer _httpServer;
    private readonly string? _statusFilePath;
    private readonly long _processStartedTickMs = Environment.TickCount64;

    private string _statusJson;
    private Task? _statusFileWrite;
    private DateTimeOffset _nextStatusRefreshUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextStatusFileWriteUtc = DateTimeOffset.MinValue;

    private DateTime _lastFileWriteUtc = DateTime.MinValue;
    private DateTimeOffset _nextFilePollUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextChatStatusPollUtc = DateTimeOffset.MinValue;
    private DateTimeOffset? _autoPublicDueUtc;
    private DateTimeOffset _lobbyStartedUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastReminderUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _nextAdaptiveMapSyncUtc = DateTimeOffset.MinValue;
    private BeaconConversionDecision _lastConversionDecision = new(
        BeaconConversionPhase.TargetClosed, false, false, false, true, false, false, false, 35.0);

    private bool _autoPublicAttemptedThisLobby;
    private bool _makeIntentionalRehostPublic;
    private bool _liveRenameDisabledForSession;
    private DateTimeOffset? _lastLiveRenameUtc;
    private DateTimeOffset _nextLiveRenameUtc;
    private string? _lastAppliedHostName;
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
        Action toggleHudCallback,
        Action<string>? logWarning = null)
    {
        _config = config;
        _logInfo = logInfo;
        _logError = logError;
        _logWarning = logWarning ?? logError;
        _toggleHudCallback = toggleHudCallback;

        _chatLimiter = new ChatRateLimiter(config.EffectiveMinChatIntervalSeconds);
        _joinDebouncer = new JoinBurstDebouncer(config.JoinGreetingDelaySeconds.Value);
        CurrentState = new BeaconState
        {
            ModName = config.ModName.Value,
            Status = BeaconStatus.Closed
        };
        _statusFilePath = GetStatusFilePath();
        _statusJson = new BeaconLobbyStatus
        {
            ChatStatus = ChatStatusSummary,
            PreferredRegion = config.PreferredRegion.Value,
            PreferredMap = config.PreferredMap.Value,
            PreferredTag = config.PreferredLobbyTag.Value,
            AutoRotate = config.AutoRotateWhenFull.Value,
            AntiSpam = config.EnableAntiSpamModeration.Value,
            ConversionPhase = _lastConversionDecision.PhaseKey,
            BatchDrop = config.BatchDropEnabled.Value,
            BatchTrigger = config.BatchTriggerPlayers.Value,
            AdaptiveMap = config.AutoAdaptiveMap.Value,
            ColdMap = config.ColdHostMap.Value,
            Target = CurrentState,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
        }.ToJson();
        _httpServer = new EmbeddedHttpServer(
            config.Token.Value,
            logInfo,
            logError,
            allowLan: config.AllowLanHttp.Value,
            statusJsonProvider: () => Volatile.Read(ref _statusJson),
            configHandler: AcceptConfigUpdate);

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

    public bool IsHostingBeaconLobby
    {
        get
        {
            var client = AmongUsClient.Instance;
            return client != null
                && LobbyBehaviour.Instance != null
                && client.NetworkMode == NetworkModes.OnlineGame
                && client.AmHost;
        }
    }

    public string LocalRegionName
    {
        get
        {
            var server = ServerManager.InstanceExists ? ServerManager.Instance : null;
            return server != null ? server.CurrentRegion?.Name ?? "" : "";
        }
    }

    public bool IsRegionMismatch =>
        IsHostingBeaconLobby && RegionHelper.IsMismatch(LocalRegionName, CurrentState.Region);

    public double LobbyUptimeSeconds =>
        IsHostingBeaconLobby ? _timerReset.ElapsedSeconds(Environment.TickCount64) : 0;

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
        _timerReset.OnLobbyStart(Environment.TickCount64);

        if (!IsHostingBeaconLobby)
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        _wasActiveHostLobby = true;
        _lobbyStartedUtc = now;
        _lastReminderUtc = now;
        _autoPublicAttemptedThisLobby = false;
        _loggedFreeChatBlockThisLobby = false;
        _makeIntentionalRehostPublic = _hostingPlanner.IsIntentionalRehost;
        _autoPublicDueUtc = _config.AutoMakePublic.Value || _makeIntentionalRehostPublic
            ? now.AddSeconds(AutoPublicDelaySeconds)
            : null;
        _lastAppliedHostName = null;
        _joinDebouncer.Cancel();
        _slotRotator.Clear();
        _conversionPlanner.ResetForNewLobby();
        _hostingPlanner.OnLobbyHosted();
        _spamPolicy.ResetForNewLobby();
        ApplyDesiredMap(now, syncLive: true);
        ApplyPreferredLobbyTag();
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

    public void OnGameStart()
    {
        var client = AmongUsClient.Instance;
        if (!_timerReset.PendingEndGame || client == null || !client.AmHost)
            return;

        var gameManager = GameManager.Instance;
        if (gameManager == null)
            return;

        _timerReset.ClearPendingEndGame();
        gameManager.RpcEndGame(GameOverReason.CrewmatesByVote, false);
        _logInfo("Ended the Beacon timer reset match with CrewmatesByVote.");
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
        _spamPolicy.ClearClient(client.Id);

        if (!_lastConversionDecision.AllowAutomatedChat)
            _chatLimiter.DropAutomatedMessages();
    }

    public void OnDisconnected(DisconnectReasons reason = DisconnectReasons.Unknown, string? customReason = null)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (!_liveRenameDisabledForSession &&
            reason is DisconnectReasons.InvalidName or DisconnectReasons.Hacking &&
            _lastLiveRenameUtc is DateTimeOffset renamedAt &&
            (now - renamedAt).TotalSeconds is >= 0 and <= HostRenameDisconnectWindowSeconds)
        {
            _liveRenameDisabledForSession = true;
            _logWarning($"Beacon live host-name sync disabled for this session after a recent rename was followed by {reason}.");
        }

        _timerReset.OnDisconnected();
        _autoPublicDueUtc = null;
        _joinDebouncer.Cancel();
        _slotRotator.Clear();
        _conversionPlanner.ResetForNewLobby();
        _chatLimiter.Clear();

        bool wasHosting = _wasActiveHostLobby;
        bool trackDisconnect = wasHosting || _hostingPlanner.Action.HasValue || RehostPolicy.IsTerminal((int)reason);
        var previousRetryUtc = _hostingPlanner.NextAttemptUtc;
        _wasActiveHostLobby = false;
        _hostingPlanner.OnDisconnected(now, (int)reason, wasHosting, _config.AutoRehostOnTimeout.Value);

        if (!trackDisconnect)
            return;

        LastDisconnectSummary = string.IsNullOrWhiteSpace(customReason)
            ? reason.ToString()
            : $"{reason} ({customReason.Trim()})";
        _logInfo($"Beacon disconnected (reason={LastDisconnectSummary}, chat={_lastFreeChatCheck.ShortStatus}).");

        if (_hostingPlanner.NextAttemptUtc is DateTimeOffset retryUtc && retryUtc != previousRetryUtc)
            _logInfo($"Beacon {GetHostingOperation(_hostingPlanner.Action)} will retry in {(retryUtc - now).TotalSeconds:0.#}s after {reason}.");
        else if (!RehostPolicy.ShouldAutoRehost((int)reason))
            _logInfo($"Beacon automatic hosting stopped after disconnect reason {reason}.");
    }

    public void OnChatReceived(PlayerControl? sourcePlayer, string? chatText)
    {
        if (!_config.EnableAntiSpamModeration.Value || !IsHostingBeaconLobby || sourcePlayer == null || sourcePlayer.AmOwner)
            return;

        var client = AmongUsClient.Instance;
        var sender = client.GetClientFromCharacter(sourcePlayer);
        if (sender == null || sender.Id == client.ClientId)
            return;

        string? identity = !string.IsNullOrWhiteSpace(sender.ProductUserId) ? $"puid:{sender.ProductUserId.Trim()}"
            : !string.IsNullOrWhiteSpace(sender.FriendCode) ? $"friend:{sender.FriendCode.Trim()}"
            : !string.IsNullOrWhiteSpace(sender.PlayerName) ? $"name:{sender.PlayerName.Trim()}"
            : null;
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        ModerationDecision decision = _spamPolicy.Evaluate(
            sender.Id, identity, chatText, nowUtc, _config.SpamKickStrikes.Value,
            _config.KickInsultsImmediately.Value, _config.BanOnRejoinSpam.Value, _config.ReactiveReplyCooldownSeconds.Value,
            moderateStartSpam: _lastConversionDecision.AllowStartSpamKick);

        if (decision.Action is ModerationAction.Kick or ModerationAction.Ban)
        {
            client.KickPlayer(sender.Id, decision.Action == ModerationAction.Ban);
            _logInfo($"Beacon moderation issued {decision.Action} for client {sender.Id}: {decision.Reason}.");
        }

        if (decision.ShouldBumpCode && !IsPaused && _lastConversionDecision.AllowAutomatedChat)
            QueueImmediateAnnouncement(isAutomated: true);
    }

    private (int StatusCode, string Json) AcceptConfigUpdate(string body)
    {
        if (!BeaconConfigUpdateRequest.TryParse(body, out var update, out string error))
            return (400, JsonSerializer.Serialize(new { ok = false, error }));

        _configUpdates.Enqueue(update);
        return (200, JsonSerializer.Serialize(new { ok = true, accepted = update }, ConfigResponseOptions));
    }

    private void ApplyConfigUpdate(BeaconConfigUpdateRequest update, DateTimeOffset nowUtc)
    {
        if (update.Region is string region)
            _config.PreferredRegion.Value = region;
        if (update.Map is string map)
            _config.PreferredMap.Value = map;
        if (update.Tag is string tag)
            _config.PreferredLobbyTag.Value = tag;
        if (update.AutoRotate is bool autoRotate)
            _config.AutoRotateWhenFull.Value = autoRotate;
        if (update.RotateMinPlayers is int rotateMin)
            _config.RotateMinPlayers.Value = rotateMin;
        if (update.MinPlayersForChat is int chatMin)
        {
            _config.MinPlayersForAutoChat.Value = chatMin;
            if (!MeetsAutoChatPlayerThreshold())
                _chatLimiter.DropAutomatedMessages();
        }
        if (update.SyncHostName is bool syncHostName)
            _config.SyncHostNameToCode.Value = syncHostName;
        if (update.AntiSpam is bool antiSpam)
            _config.EnableAntiSpamModeration.Value = antiSpam;
        if (update.BatchDrop is bool batchDrop)
            _config.BatchDropEnabled.Value = batchDrop;
        if (update.BatchTrigger is int batchTrigger)
            _config.BatchTriggerPlayers.Value = Math.Clamp(batchTrigger, 2, 15);
        if (update.AdaptiveMap is bool adaptiveMap)
            _config.AutoAdaptiveMap.Value = adaptiveMap;
        if (update.ColdMap is string coldMap)
            _config.ColdHostMap.Value = coldMap;
        _config.Save();

        var client = AmongUsClient.Instance;
        bool connected = client != null && client.AmConnected;
        bool onlineHost = connected && client!.AmHost && client.NetworkMode == NetworkModes.OnlineGame;
        bool switchingRegion = onlineHost && !string.IsNullOrWhiteSpace(update.Region) &&
            !RegionHelper.MatchesPreference(LocalRegionName, update.Region);
        if (switchingRegion || update.Rehost == true)
        {
            if (_hostingPlanner.RequestIntentionalRehost(nowUtc, waitForDisconnect: connected) && connected)
                client!.ExitGame(DisconnectReasons.ExitGame);
        }
        else if (onlineHost && IsHostingBeaconLobby)
        {
            if (update.Map != null || update.ColdMap != null || update.AdaptiveMap != null)
                ApplyDesiredMap(nowUtc, syncLive: true);
            if (update.Tag != null)
                ApplyPreferredLobbyTag();
        }

        RefreshLobbyStatus(nowUtc);
    }

    public void TogglePause()
    {
        IsPaused = !IsPaused;
        if (IsPaused)
            _chatLimiter.Clear();
    }

    public void QueueImmediateAnnouncement() => QueueImmediateAnnouncement(isAutomated: false);

    private void QueueImmediateAnnouncement(bool isAutomated)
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
        _chatLimiter.Enqueue(msg, isAutomated);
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
                if (!IsPaused)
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

            case BeaconCommandKind.SetRegion:
                ShowLocalChat($"Preferred region set to {parsed.Argument}.");
                ApplyConfigUpdate(new BeaconConfigUpdateRequest { Region = parsed.Argument }, now);
                break;

            case BeaconCommandKind.SetMap:
                ApplyConfigUpdate(new BeaconConfigUpdateRequest { Map = parsed.Argument }, now);
                ShowLocalChat($"Preferred map set to {parsed.Argument}.");
                break;

            case BeaconCommandKind.SetTag:
                ApplyConfigUpdate(new BeaconConfigUpdateRequest { Tag = parsed.Argument }, now);
                ShowLocalChat($"Preferred tag set to {parsed.Argument}.");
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
        if (_timerReset.PendingEndGame && ShipStatus.Instance != null)
            OnGameStart();

        _chatLimiter.UpdateMinInterval(_config.EffectiveMinChatIntervalSeconds);
        _joinDebouncer.UpdateDelay(_config.JoinGreetingDelaySeconds.Value);

        if (nowUtc >= _nextChatStatusPollUtc)
        {
            _nextChatStatusPollUtc = nowUtc.AddSeconds(ChatStatusPollIntervalSeconds);
            RefreshFreeChatStatus();
        }

        DrainSyncInputs(nowUtc);
        while (_configUpdates.TryDequeue(out var update))
            ApplyConfigUpdate(update, nowUtc);

        if (nowUtc >= _nextStatusRefreshUtc)
            RefreshLobbyStatus(nowUtc);
        QueueLobbyStatusFileWrite(nowUtc);

        if (!IsHostingBeaconLobby)
        {
            _lastConversionDecision = EvaluateConversion(nowUtc);
            HandleLobbyHosting(nowUtc);
            return;
        }

        if (TryStartTimerReset())
            return;

        _lastConversionDecision = EvaluateConversion(nowUtc);
        if (_lastConversionDecision.ShouldFlushRehost)
        {
            _logInfo("Beacon batch-drop wave completed; cleanly rehosting for the next fill wave.");
            if (_hostingPlanner.RequestIntentionalRehost(nowUtc, waitForDisconnect: true))
                AmongUsClient.Instance?.ExitGame(DisconnectReasons.ExitGame);
            return;
        }

        HandleAutoPublic(nowUtc);
        SyncAdaptiveMap(nowUtc);
        SyncLiveHostName(nowUtc);
        HandleAnnouncements(nowUtc);
        HandleSlotRotation(nowUtc);
        DrainChatQueue(nowUtc);
    }

    internal void RefreshLobbyStatus() => RefreshLobbyStatus(DateTimeOffset.UtcNow);

    private void RefreshLobbyStatus(DateTimeOffset nowUtc)
    {
        _nextStatusRefreshUtc = nowUtc.AddSeconds(StatusRefreshIntervalSeconds);

        try
        {
            var client = AmongUsClient.Instance;
            bool connected = client != null && client.AmConnected;
            bool hosting = connected && IsHostingBeaconLobby;
            bool inGame = connected && ShipStatus.Instance != null;
            bool offline = !hosting && !inGame;

            string code = connected && client!.GameId != 32
                ? RoomCodeValidator.Normalize(GameCode.IntToGameName(client.GameId)) ?? ""
                : "";
            int players = offline ? 0 : GetCurrentPlayerCount();
            var options = offline ? null : GameOptionsManager.Instance?.CurrentGameOptions;
            byte? mapId = options?.MapId;

            long nowMilliseconds = Environment.TickCount64;
            int uptime = offline ? 0 : Math.Max(0, (int)_timerReset.ElapsedSeconds(nowMilliseconds));
            int? liveRemaining = offline ? null : GetLiveLobbySecondsRemaining();
            int? timerRemaining = offline ? null : Math.Max(0, liveRemaining ?? (MaxLobbyLifetimeSeconds - uptime));
            int? resetIn = offline || !_config.AutoStartAtNineMinutes.Value
                ? null
                : _timerReset.SecondsUntilReset(liveRemaining, _config.AutoStartElapsedSeconds.Value, nowMilliseconds);

            var status = new BeaconLobbyStatus
            {
                State = hosting ? "open" : inGame ? "in-game" : "offline",
                Code = code,
                Region = LocalRegionName,
                Players = players,
                MaxPlayers = options?.MaxPlayers ?? 15,
                IsPublic = connected && client!.IsGamePublic,
                UptimeSeconds = uptime,
                TimerRemainingSeconds = timerRemaining,
                ResetInSeconds = resetIn,
                ChatStatus = ChatStatusSummary,
                Paused = IsPaused,
                Map = mapId is byte id ? BeaconLobbyPreferences.GetMapName(id) : "",
                MapId = mapId,
                LobbyTag = offline ? "" : ReadHostLobbyTag(),
                HostName = offline ? "" : PlayerControl.LocalPlayer?.Data?.PlayerName ?? "",
                PreferredRegion = _config.PreferredRegion.Value,
                PreferredMap = _config.PreferredMap.Value,
                PreferredTag = _config.PreferredLobbyTag.Value,
                AutoRotate = _config.AutoRotateWhenFull.Value,
                AntiSpam = _config.EnableAntiSpamModeration.Value,
                KickedCount = _spamPolicy.KickedCount,
                ConversionPhase = _lastConversionDecision.PhaseKey,
                BatchDrop = _config.BatchDropEnabled.Value,
                BatchTrigger = _config.BatchTriggerPlayers.Value,
                AdaptiveMap = _config.AutoAdaptiveMap.Value,
                ColdMap = _config.ColdHostMap.Value,
                ProcessUptimeSeconds = Math.Max(0, (int)((nowMilliseconds - _processStartedTickMs) / 1000L)),
                AuthSuspectedExpired = _hostingPlanner.IsAuthSuspectedExpired,
                Target = CurrentState,
                UpdatedAt = nowUtc.ToUnixTimeSeconds()
            };
            Volatile.Write(ref _statusJson, status.ToJson());
        }
        catch (Exception ex)
        {
            _logError($"Failed to refresh Beacon lobby status: {ex.Message}");
        }
    }

    private void QueueLobbyStatusFileWrite(DateTimeOffset nowUtc)
    {
        if (_statusFilePath is not string path || nowUtc < _nextStatusFileWriteUtc || _statusFileWrite?.IsCompleted == false)
            return;

        _nextStatusFileWriteUtc = nowUtc.AddSeconds(StatusFileWriteIntervalSeconds);
        string json = Volatile.Read(ref _statusJson);
        _statusFileWrite = Task.Run(() => FileStateTransport.TryWriteAtomic(path, json));
    }

    private static string? GetStatusFilePath()
    {
        try
        {
            string? starDataPath = Environment.GetEnvironmentVariable("STAR_DATA_PATH");
            string? gameRoot = string.IsNullOrWhiteSpace(starDataPath)
                ? BepInEx.Paths.GameRootPath
                : Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(starDataPath)));
            return string.IsNullOrWhiteSpace(gameRoot) ? null : Path.Combine(gameRoot, "lobby_state.json");
        }
        catch
        {
            return null;
        }
    }

    private bool TryStartTimerReset()
    {
        bool enabled = _config.AutoStartAtNineMinutes.Value;
        if (!enabled || !_timerReset.CanAttempt || AmongUsClient.Instance?.AmConnected != true)
            return false;

        var startManager = GameStartManager.Instance;
        if (startManager == null || startManager.startState != GameStartManager.StartingStates.NotStarting)
            return false;

        int? remainingSeconds = GetLiveLobbySecondsRemaining();
        long nowMilliseconds = Environment.TickCount64;
        if (!_timerReset.TryStart(enabled, remainingSeconds, _config.AutoStartElapsedSeconds.Value, nowMilliseconds))
            return false;

        string timing = remainingSeconds is int remaining
            ? $"{remaining}s remaining on the live timer"
            : $"{_timerReset.ElapsedSeconds(nowMilliseconds):0.0}s elapsed (live timer unavailable)";

        int playerCount = GetCurrentPlayerCount();
        if (playerCount < 4)
        {
            _timerReset.ClearPendingEndGame();
            _logInfo($"Beacon lobby has {playerCount}/4 players at timer reset ({timing}); cleanly rehosting instead of BeginGame.");
            if (_hostingPlanner.RequestIntentionalRehost(DateTimeOffset.UtcNow, waitForDisconnect: true))
                AmongUsClient.Instance?.ExitGame(DisconnectReasons.ExitGame);
            return true;
        }

        int previousMinPlayers = startManager.MinPlayers;
        try
        {
            startManager.MinPlayers = 1;
            _logInfo($"Starting a match to reset the Beacon lobby timer ({timing}).");
            startManager.BeginGame();
        }
        catch (Exception ex)
        {
            _timerReset.ClearPendingEndGame();
            _logError($"Failed to start the Beacon timer reset match: {ex}");
            if (startManager != null)
                startManager.MinPlayers = previousMinPlayers;
        }

        return true;
    }

    private static int? GetLiveLobbySecondsRemaining()
    {
        try
        {
            var hud = HudManager.InstanceExists ? HudManager.Instance : null;
            var timerUI = hud != null ? hud.LobbyTimerExtensionUI : null;
            var timerText = timerUI != null ? timerUI.timerText : null;
            return timerText != null && timerText.gameObject.activeInHierarchy
                ? timerText.GetSecondsRemaining()
                : null;
        }
        catch
        {
            return null;
        }
    }

    private void HandleLobbyHosting(DateTimeOffset nowUtc)
    {
        bool autoHostEnabled = _config.AutoHostOnStartup.Value;
        bool autoRehostEnabled = _config.AutoRehostOnTimeout.Value;
        _hostingPlanner.CancelDisabledAttempts(autoHostEnabled, autoRehostEnabled);
        if (!_hostingPlanner.StartupPending && !_hostingPlanner.Action.HasValue)
            return;

        if (_hostingPlanner.IsAttemptTimedOut(nowUtc))
            ScheduleHostingRetry(nowUtc, "lobby creation timed out", isTimeout: true);

        var client = AmongUsClient.Instance;
        bool canCreate = client != null && !client.AmConnected && LobbyBehaviour.Instance == null && ShipStatus.Instance == null;
        var ps = canCreate ? PSManager.Instance : null;
        bool inMainMenu = SceneManager.GetActiveScene().name == "MainMenu";
        bool startupReady = autoHostEnabled && _hostingPlanner.StartupPending && ps != null &&
            inMainMenu && IsSignedInForOnlinePlay();
        bool rehostReady = ps != null && (!_hostingPlanner.IsIntentionalRehost || (inMainMenu && IsSignedInForOnlinePlay()));

        var attempt = _hostingPlanner.PollDue(nowUtc, startupReady, rehostReady: rehostReady);
        if (attempt is null || ps == null)
            return;

        try
        {
            GameModes gameMode = attempt == LobbyHostAttempt.Startup ? GameModes.Normal : GetRehostGameMode();
            string region = SelectPreferredRegion();
            _logInfo($"Beacon {GetHostingOperation(attempt)} is creating a vanilla lobby in {region}.");

            var eos = EOSManager.InstanceExists ? EOSManager.Instance : null;
            if (eos != null && eos.IsFreechatAllowed())
            {
                var multiplayer = DataManager.Settings?.Multiplayer;
                if (multiplayer != null)
                    multiplayer.ChatMode = QuickChatModes.FreeChatOrQuickChat;
            }

            GameOptionsManager.Instance?.SwitchGameMode(gameMode);
            ApplyDesiredMap(nowUtc, syncLive: false);
            ApplyPreferredLobbyTag();
            if (_config.SyncHostNameToCode.Value)
                DataManager.Player.Customization.Name = GetDesiredHostName(nowUtc);

            ps.CreateGame(gameMode);
        }
        catch (Exception ex)
        {
            ScheduleHostingRetry(nowUtc, ex.Message);
        }
    }

    private string GetDesiredMapName(DateTimeOffset nowUtc)
    {
        string effectiveStatus = CurrentState.GetEffectiveStatus(nowUtc, _config.StaleSeconds.Value, IsManualOverride);
        byte? currentMapId = GameOptionsManager.Instance?.CurrentGameOptions?.MapId;
        string? currentMapName = currentMapId is byte id ? BeaconLobbyPreferences.GetMapName(id) : null;
        return AdaptiveMapPolicy.SelectDesiredMap(
            enabled: _config.AutoAdaptiveMap.Value,
            preferredWarmMap: _config.PreferredMap.Value,
            coldMap: _config.ColdHostMap.Value,
            targetEffectiveStatus: effectiveStatus,
            hasValidRoomCode: CurrentState.HasValidRoomCode,
            targetPlayers: CurrentState.Players,
            coldHostMaxPlayers: _config.ColdHostMaxPlayers.Value,
            warmHostMapPlayers: _config.WarmHostMapPlayers.Value,
            currentMapName: currentMapName);
    }

    private void SyncAdaptiveMap(DateTimeOffset nowUtc)
    {
        if (!_config.AutoAdaptiveMap.Value || nowUtc < _nextAdaptiveMapSyncUtc)
            return;

        _nextAdaptiveMapSyncUtc = nowUtc.AddSeconds(AdaptiveMapSyncIntervalSeconds);
        string desiredMap = GetDesiredMapName(nowUtc);
        if (!BeaconLobbyPreferences.TryParseMap(desiredMap, out byte desiredId, out string canonical))
            return;

        byte? currentId = GameOptionsManager.Instance?.CurrentGameOptions?.MapId;
        if (currentId == desiredId)
            return;

        ApplyMapById(desiredId, syncLive: true);
        _logInfo($"Beacon auto-adaptive map switched live to {canonical} (Host players={CurrentState.Players}, phase={_lastConversionDecision.PhaseKey}).");
    }

    private void ApplyDesiredMap(DateTimeOffset nowUtc, bool syncLive)
    {
        string desired = GetDesiredMapName(nowUtc);
        if (!BeaconLobbyPreferences.TryParseMap(desired, out byte mapId, out _))
        {
            _logError($"Invalid Beacon map '{desired}'.");
            return;
        }

        ApplyMapById(mapId, syncLive);
    }

    private void ApplyMapById(byte mapId, bool syncLive)
    {
        try
        {
            var options = GameOptionsManager.Instance;
            if (options == null)
                return;

            options.GameHostOptions?.SetByte(ByteOptionNames.MapId, mapId);
            options.normalGameHostOptions?.SetByte(ByteOptionNames.MapId, mapId);
            options.SaveNormalHostOptions();

            if (syncLive && options.CurrentGameOptions is { } current)
            {
                current.SetByte(ByteOptionNames.MapId, mapId);
                var manager = GameManager.Instance;
                if (manager != null)
                    manager.LogicOptions?.SyncOptions();
            }
        }
        catch (Exception ex)
        {
            _logError($"Failed to apply Beacon map: {ex.Message}");
        }
    }

    private void ApplyPreferredLobbyTag()
    {
        if (!BeaconLobbyPreferences.TryParseLobbyTag(_config.PreferredLobbyTag.Value, out string tag))
        {
            _logError($"Invalid Beacon preferred lobby tag '{_config.PreferredLobbyTag.Value}'.");
            return;
        }

        try
        {
            var multiplayer = DataManager.Settings.Multiplayer;
            var tags = new Il2CppSystem.Collections.Generic.HashSet<string>();
            if (tag != "None")
            {
                string wireTag = tag;
                var validTags = multiplayer.ValidGameFilterOptions?.FilterTags;
                if (validTags != null)
                {
                    foreach (string candidate in validTags)
                    {
                        if (ParseGameTag(candidate) == tag)
                        {
                            wireTag = candidate;
                            break;
                        }
                    }
                }
                tags.Add(wireTag);
            }
            multiplayer.HostGameFilterOptions = new GameFilterOptions
            {
                FilterTags = tags,
                LastRefreshTime = multiplayer.HostGameFilterOptions?.LastRefreshTime ?? default
            };
        }
        catch (Exception ex)
        {
            _logError($"Failed to apply Beacon preferred lobby tag: {ex.Message}");
        }
    }

    private static string ReadHostLobbyTag()
    {
        try
        {
            var tags = DataManager.Settings?.Multiplayer?.HostGameFilterOptions?.FilterTags;
            if (tags == null)
                return "";
            foreach (string tag in tags)
                return ParseGameTag(tag);
            return "None";
        }
        catch
        {
            return "";
        }
    }

    private static string ParseGameTag(string tag)
    {
        const string defaultTagPrefix = "DefaultFilterTag_";
        if (tag.StartsWith(defaultTagPrefix, StringComparison.OrdinalIgnoreCase))
            tag = tag[defaultTagPrefix.Length..];
        return BeaconLobbyPreferences.TryParseLobbyTag(tag, out string canonical) ? canonical : tag;
    }

    private string GetDesiredHostName(DateTimeOffset nowUtc) =>
        HostNameFormatter.FormatHostName(CurrentState, nowUtc, _config.StaleSeconds.Value,
            IsManualOverride, fallbackName: _config.FallbackHostName.Value);

    private void SyncLiveHostName(DateTimeOffset nowUtc)
    {
        if (!_config.SyncHostNameToCode.Value || _liveRenameDisabledForSession ||
            _lobbyStartedUtc == DateTimeOffset.MinValue ||
            nowUtc < _lobbyStartedUtc.AddSeconds(AutoPublicDelaySeconds) ||
            nowUtc < _nextLiveRenameUtc)
            return;

        var local = PlayerControl.LocalPlayer;
        if (local == null || !local.AmOwner || local.Data == null)
            return;

        string desiredName = GetDesiredHostName(nowUtc);
        if (desiredName == _lastAppliedHostName)
            return;

        _nextLiveRenameUtc = nowUtc.AddSeconds(HostRenameIntervalSeconds);
        try
        {
            DataManager.Player.Customization.Name = desiredName;
            if (local.Data.PlayerName != desiredName)
            {
                _lastLiveRenameUtc = nowUtc;
                local.RpcSetName(desiredName);
            }
            _lastAppliedHostName = desiredName;
        }
        catch (Exception ex)
        {
            _logError($"Failed to sync the Beacon host name: {ex.Message}");
        }
    }

    private static bool IsSignedInForOnlinePlay()
    {
        var eos = DestroyableSingleton<EOSManager>.InstanceExists ? DestroyableSingleton<EOSManager>.Instance : null;
        var account = AccountManager.InstanceExists ? AccountManager.Instance : null;
        return eos != null && eos.HasFinishedLoginFlow() && account != null && account.CanPlayOnline();
    }

    private string SelectPreferredRegion()
    {
        var server = ServerManager.Instance;
        if (server == null)
            throw new InvalidOperationException("ServerManager is unavailable");

        var currentRegion = server.CurrentRegion;
        string preferred = _config.PreferredRegion.Value;
        if (!string.IsNullOrWhiteSpace(preferred) && !RegionHelper.MatchesPreference(currentRegion?.Name, preferred))
        {
            var regions = server.AvailableRegions;
            if (regions == null || regions.Length == 0)
                throw new InvalidOperationException("the region list is unavailable");

            foreach (var region in regions)
            {
                if (region == null || !RegionHelper.MatchesPreference(region.Name, preferred))
                    continue;

                server.SetRegion(region);
                _logInfo($"Beacon selected region {region.Name}.");
                return region.Name;
            }

            if (currentRegion != null)
                _logInfo($"Beacon found no region matching '{preferred}'. Keeping {currentRegion.Name}.");
        }

        return currentRegion?.Name ?? throw new InvalidOperationException("the current region is unavailable");
    }

    private static GameModes GetRehostGameMode()
    {
        try
        {
            return GameOptionsManager.Instance?.CurrentGameOptions?.GameMode ?? GameModes.Normal;
        }
        catch
        {
            return GameModes.Normal;
        }
    }

    private void ScheduleHostingRetry(DateTimeOffset nowUtc, string reason, bool isTimeout = false)
    {
        _hostingPlanner.ScheduleRetry(nowUtc, isTimeout);
        if (_hostingPlanner.IsAuthSuspectedExpired)
            _logWarning($"Beacon EOS/auth session likely expired after {_hostingPlanner.ConsecutiveTimeouts} consecutive lobby creation timeouts.");
        if (_hostingPlanner.NextAttemptUtc is DateTimeOffset retryUtc)
            _logError($"Beacon {GetHostingOperation(_hostingPlanner.Action)} failed ({reason}). Retrying in {(retryUtc - nowUtc).TotalSeconds:0.#}s.");
    }

    private static string GetHostingOperation(LobbyHostAttempt? attempt) =>
        attempt == LobbyHostAttempt.Startup ? "startup auto-host" : "auto-rehost";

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
            && _lastConversionDecision.AllowAutomatedChat)
        {
            _lastAnnouncedCode = incoming.RoomCode;
            _lastReminderUtc = nowUtc;
            QueueImmediateAnnouncement(isAutomated: true);
        }
    }

    private void HandleAutoPublic(DateTimeOffset nowUtc)
    {
        if (_autoPublicAttemptedThisLobby)
            return;

        if (!_config.AutoMakePublic.Value && !_makeIntentionalRehostPublic)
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

    private BeaconConversionDecision EvaluateConversion(DateTimeOffset nowUtc)
    {
        string effectiveStatus = CurrentState.GetEffectiveStatus(nowUtc, _config.StaleSeconds.Value, IsManualOverride);
        int beaconPlayers = IsHostingBeaconLobby ? GetCurrentPlayerCount() : 0;
        return _conversionPlanner.Evaluate(
            targetEffectiveStatus: effectiveStatus,
            hasValidRoomCode: CurrentState.HasValidRoomCode,
            targetPlayers: CurrentState.Players,
            beaconPlayers: beaconPlayers,
            nowUtc: nowUtc,
            batchDropEnabled: _config.BatchDropEnabled.Value,
            coldHostMaxPlayers: _config.ColdHostMaxPlayers.Value,
            warmHostPausePlayers: _config.WarmHostPausePlayers.Value,
            batchTriggerPlayers: _config.BatchTriggerPlayers.Value,
            batchEarlyTriggerPlayers: _config.BatchEarlyTriggerPlayers.Value,
            batchEarlyHoldSeconds: _config.BatchEarlyHoldSeconds.Value,
            batchDropDurationSeconds: _config.BatchDropDurationSeconds.Value,
            warmMinPlayersForChat: _config.MinPlayersForAutoChat.Value,
            configuredReminderSeconds: _config.ReminderIntervalSeconds.Value);
    }

    private void HandleAnnouncements(DateTimeOffset nowUtc)
    {
        if (IsPaused || !_lastFreeChatCheck.CanSendFreeChat)
            return;

        if (!_lastConversionDecision.AllowAutomatedChat)
        {
            _chatLimiter.DropAutomatedMessages();
            return;
        }

        if (_lastConversionDecision.ShouldTriggerBatchAnnouncement)
        {
            _joinDebouncer.Cancel();
            _lastReminderUtc = nowUtc;
            if (CurrentState.HasValidRoomCode)
                _lastAnnouncedCode = CurrentState.RoomCode;
            _logInfo($"Beacon batch-drop triggered at {GetCurrentPlayerCount()}/15 players (Host={CurrentState.Players}/15, code={CurrentState.RoomCode}).");
            _chatLimiter.Enqueue(BuildFormattedMessage(nowUtc), isAutomated: true);
            return;
        }

        if (_joinDebouncer.PollDue(nowUtc))
        {
            _lastReminderUtc = nowUtc;
            if (CurrentState.HasValidRoomCode)
                _lastAnnouncedCode = CurrentState.RoomCode;
            _chatLimiter.Enqueue(BuildFormattedMessage(nowUtc), isAutomated: true);
            return;
        }

        double reminderSeconds = Math.Max(5.0, _lastConversionDecision.EffectiveReminderSeconds);
        double sinceReminder = (nowUtc - _lastReminderUtc).TotalSeconds;
        double sinceLastSend = _chatLimiter.LastSentUtc == DateTimeOffset.MinValue
            ? double.MaxValue
            : (nowUtc - _chatLimiter.LastSentUtc).TotalSeconds;

        if (sinceReminder >= reminderSeconds && sinceLastSend >= reminderSeconds)
        {
            _lastReminderUtc = nowUtc;
            _chatLimiter.Enqueue(BuildFormattedMessage(nowUtc), isAutomated: true);
        }
    }

    private void HandleSlotRotation(DateTimeOffset nowUtc)
    {
        if (!_config.AutoRotateWhenFull.Value || !_lastConversionDecision.AllowSlotRotation)
            return;

        var client = AmongUsClient.Instance;
        if (client == null || PlayerControl.AllPlayerControls == null)
            return;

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
            nowUtc,
            rotateMinPlayers: _config.RotateMinPlayers.Value);

        if (!targetId.HasValue)
            return;

        ExecuteRotateKick(client, targetId.Value);
    }

    private void ExecuteRotateKick(AmongUsClient client, int targetId)
    {
        _slotRotator.RecordLeave(targetId);
        if (!IsClientConnected(client, targetId))
            return;

        client.KickPlayer(targetId, false);
        _logInfo($"Rotated out oldest remote clientId={targetId} (never banned).");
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
        if (_chatLimiter.PendingCount == 0)
            return;

        if (!_lastConversionDecision.AllowAutomatedChat)
            _chatLimiter.DropAutomatedMessages();

        var local = PlayerControl.LocalPlayer;
        if (local == null || _chatLimiter.PendingCount == 0)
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

    private string BuildFormattedMessage(DateTimeOffset nowUtc) =>
        TemplateFormatter.FormatAnnouncement(
            CurrentState,
            nowUtc,
            _config.StaleSeconds.Value,
            IsManualOverride,
            _config.TemplateOpen.Value,
            _config.TemplateInGame.Value,
            _config.TemplateClosed.Value,
            hidePlayerCount: _lastConversionDecision.HideTargetPlayerCount,
            useBatchDropTemplate: _lastConversionDecision.UseBatchDropTemplate,
            templateBatchDrop: _config.TemplateBatchDrop.Value);

    private bool MeetsAutoChatPlayerThreshold() =>
        AutoChatPolicy.MeetsPlayerThreshold(GetCurrentPlayerCount(), _config.MinPlayersForAutoChat.Value);

    // Client records reflect joins and leaves before player objects finish spawning or despawning.
    private static int GetCurrentPlayerCount() =>
        AmongUsClient.Instance?.allClients?.Count ?? PlayerControl.AllPlayerControls?.Count ?? 0;

    private static void ShowLocalChat(string message)
    {
        var chat = HudManager.InstanceExists ? HudManager.Instance.Chat : null;
        var local = PlayerControl.LocalPlayer;
        if (chat != null && local != null)
            chat.AddChat(local, $"[LobbyBeacon] {message}", false);
    }

    public void Dispose() => _httpServer.Dispose();
}
