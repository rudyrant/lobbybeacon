using AmongUs.GameOptions;
using InnerNet;
using LobbyBeacon.Config;
using LobbyBeacon.Core;
using LobbyBeacon.Sync;
using UnityEngine;

namespace LobbyBeacon.Modes;

public sealed class PublisherController
{
    private const double PlayerDebounceSeconds = 1.0;
    private const double HeartbeatSeconds = 20.0;

    private readonly BeaconConfig _config;
    private readonly Action<string> _logInfo;
    private readonly Action<string> _logError;

    private long _seq;
    private string _currentStatus = BeaconStatus.Closed;
    private bool _inEndGameSummary;
    private DateTimeOffset? _debouncedPublishAtUtc;
    private DateTimeOffset _lastPublishUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHeartbeatUtc = DateTimeOffset.MinValue;

    public PublisherController(BeaconConfig config, Action<string> logInfo, Action<string> logError)
    {
        _config = config;
        _logInfo = logInfo;
        _logError = logError;
        CurrentState = new BeaconState
        {
            ModName = _config.ModName.Value,
            Status = BeaconStatus.Closed,
            UpdatedUtc = DateTimeOffset.UtcNow
        };
    }

    public BeaconState CurrentState { get; private set; }
    public string LastSyncInfo { get; private set; } = "Not published yet";
    public string LastCopyNotice { get; private set; } = "";

    public void OnGameJoined()
    {
        if (!IsOnlineHost(out _))
            return;
        _inEndGameSummary = false;
        if (_currentStatus == BeaconStatus.Closed)
            _currentStatus = ResolveLiveHostStatus();
        _debouncedPublishAtUtc = DateTimeOffset.UtcNow.AddSeconds(PlayerDebounceSeconds);
    }

    public void OnLobbyStart()
    {
        if (!IsOnlineHost(out _))
            return;
        _inEndGameSummary = false;
        _currentStatus = BeaconStatus.InLobby;
        _debouncedPublishAtUtc = null;
        PublishSnapshot(BeaconStatus.InLobby);
    }

    public void OnPlayersChanged()
    {
        if (!IsOnlineHost(out _))
            return;
        if (_currentStatus == BeaconStatus.Closed)
            _currentStatus = ResolveLiveHostStatus();
        _debouncedPublishAtUtc = DateTimeOffset.UtcNow.AddSeconds(PlayerDebounceSeconds);
    }

    public void OnGameStart()
    {
        if (!IsOnlineHost(out _))
            return;
        _inEndGameSummary = false;
        _currentStatus = BeaconStatus.InGame;
        _debouncedPublishAtUtc = null;
        PublishSnapshot(BeaconStatus.InGame);
    }

    public void OnGameEnd()
    {
        if (!IsOnlineHost(out _))
            return;
        _inEndGameSummary = true;
        _currentStatus = BeaconStatus.InLobby;
        _debouncedPublishAtUtc = null;
        PublishSnapshot(BeaconStatus.InLobby);
    }

    public void OnDisconnected()
    {
        _inEndGameSummary = false;
        _currentStatus = BeaconStatus.Closed;
        _debouncedPublishAtUtc = null;
        PublishClosedState();
    }

    public void ForcePublish()
    {
        if (IsOnlineHost(out _))
        {
            string status = ResolveLiveHostStatus();
            _currentStatus = status;
            PublishSnapshot(status);
        }
        else
        {
            PublishClosedState();
        }
    }

    public void Tick(DateTimeOffset nowUtc)
    {
        if (_debouncedPublishAtUtc.HasValue && nowUtc >= _debouncedPublishAtUtc.Value)
        {
            _debouncedPublishAtUtc = null;
            if (IsOnlineHost(out _))
            {
                string status = _currentStatus == BeaconStatus.Closed ? ResolveLiveHostStatus() : _currentStatus;
                _currentStatus = status;
                PublishSnapshot(status);
            }
        }

        if ((nowUtc - _lastHeartbeatUtc).TotalSeconds >= HeartbeatSeconds)
        {
            _lastHeartbeatUtc = nowUtc;
            if (IsOnlineHost(out _))
            {
                string status = ResolveLiveHostStatus();
                _currentStatus = status;
                PublishSnapshot(status);
            }
        }
    }

    public bool CopyInviteToClipboard()
    {
        if (!CurrentState.HasValidRoomCode)
        {
            LastCopyNotice = "No active 6-letter code";
            return false;
        }

        string invite = TemplateFormatter.FormatInviteString(CurrentState);
        GUIUtility.systemCopyBuffer = invite;
        LastCopyNotice = $"Copied {CurrentState.RoomCode}";
        _logInfo($"Copied invite to clipboard: {invite}");
        return true;
    }

    private string ResolveLiveHostStatus()
    {
        if (_inEndGameSummary)
            return BeaconStatus.InLobby;
        return ShipStatus.Instance != null ? BeaconStatus.InGame : BeaconStatus.InLobby;
    }

    private static bool IsOnlineHost(out AmongUsClient? client)
    {
        client = AmongUsClient.Instance;
        return client != null
            && client.AmHost
            && client.NetworkMode == NetworkModes.OnlineGame
            && client.GameId != 32;
    }

    private void PublishSnapshot(string status)
    {
        if (!IsOnlineHost(out var client) || client is null)
            return;

        string? rawCode = GameCode.IntToGameName(client.GameId);
        string? validCode = RoomCodeValidator.Normalize(rawCode);
        if (validCode is null)
            return;

        string region = ServerManager.Instance?.CurrentRegion?.Name ?? "";
        int players = client.allClients != null ? client.allClients.Count : 0;
        if (players == 0 && PlayerControl.AllPlayerControls != null)
            players = PlayerControl.AllPlayerControls.Count;

        int maxPlayers = 15;
        string mapName = "Skeld";
        try
        {
            IGameOptions? opts = GameOptionsManager.Instance?.CurrentGameOptions;
            if (opts != null)
            {
                maxPlayers = Math.Max(1, opts.MaxPlayers);
                mapName = MapIdToName(opts.MapId);
            }
        }
        catch
        {
            // Keep safe defaults if GameOptionsManager is transitioning.
        }

        _seq++;
        var state = new BeaconState
        {
            RoomCode = validCode,
            Region = region,
            Status = status,
            Players = players,
            MaxPlayers = maxPlayers,
            Map = mapName,
            ModName = _config.ModName.Value,
            UpdatedUtc = DateTimeOffset.UtcNow,
            Seq = _seq
        };

        DispatchState(state);
    }

    private void PublishClosedState()
    {
        _seq++;
        string region = ServerManager.Instance?.CurrentRegion?.Name ?? "";
        var state = new BeaconState
        {
            RoomCode = "",
            Region = region,
            Status = BeaconStatus.Closed,
            Players = 0,
            MaxPlayers = CurrentState.MaxPlayers,
            Map = CurrentState.Map,
            ModName = _config.ModName.Value,
            UpdatedUtc = DateTimeOffset.UtcNow,
            Seq = _seq
        };

        DispatchState(state);
    }

    private void DispatchState(BeaconState state)
    {
        CurrentState = state;
        _lastPublishUtc = DateTimeOffset.UtcNow;

        var channels = new List<string>(2);
        if (_config.EnableSharedFile.Value)
        {
            if (FileStateTransport.TryWriteAtomic(_config.StateFilePath.Value, state, out string? err))
                channels.Add("File");
            else if (!string.IsNullOrEmpty(err))
                _logError($"Failed writing state.json: {err}");
        }

        string pushUrl = _config.PushUrl.Value.Trim();
        if (!string.IsNullOrEmpty(pushUrl))
        {
            HttpPushClient.PushInBackground(pushUrl, state, _config.Token.Value, err => _logError(err));
            channels.Add("HTTP");
        }

        LastSyncInfo = channels.Count > 0 ? $"Sent ({string.Join("+", channels)})" : "No transport enabled";
    }

    private static string MapIdToName(byte mapId) =>
        (MapNames)mapId switch
        {
            MapNames.Skeld => "Skeld",
            MapNames.MiraHQ => "MiraHQ",
            MapNames.Polus => "Polus",
            MapNames.Dleks => "Dleks",
            MapNames.Airship => "Airship",
            MapNames.Fungle => "Fungle",
            _ => $"Map{mapId}"
        };

    public double SecondsSinceLastPublish(DateTimeOffset nowUtc) =>
        _lastPublishUtc == DateTimeOffset.MinValue ? -1 : (nowUtc - _lastPublishUtc).TotalSeconds;
}
