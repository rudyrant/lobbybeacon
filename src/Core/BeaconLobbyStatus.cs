using System.Text.Json;

namespace LobbyBeacon.Core;

internal sealed record BeaconLobbyStatus
{
    public string State { get; init; } = "offline";
    public string Code { get; init; } = "";
    public string Region { get; init; } = "";
    public int Players { get; init; }
    public int MaxPlayers { get; init; } = 15;
    public bool IsPublic { get; init; }
    public int UptimeSeconds { get; init; }
    public int? TimerRemainingSeconds { get; init; }
    public int? ResetInSeconds { get; init; }
    public string ChatStatus { get; init; } = "";
    public bool Paused { get; init; }
    public string Map { get; init; } = "";
    public byte? MapId { get; init; }
    public string LobbyTag { get; init; } = "";
    public string HostName { get; init; } = "";
    public string PreferredRegion { get; init; } = "";
    public string PreferredMap { get; init; } = "";
    public string PreferredTag { get; init; } = "";
    public bool AutoRotate { get; init; }
    public bool AntiSpam { get; init; }
    public int KickedCount { get; init; }
    public string ConversionPhase { get; init; } = "";
    public bool BatchDrop { get; init; }
    public int BatchTrigger { get; init; }
    public bool AdaptiveMap { get; init; }
    public string ColdMap { get; init; } = "";
    public int ProcessUptimeSeconds { get; init; }
    public bool AuthSuspectedExpired { get; init; }
    public BeaconState Target { get; init; } = new();
    public long UpdatedAt { get; init; }

    public string ToJson() => JsonSerializer.Serialize(new
    {
        ok = true,
        mode = "Beacon",
        state = State,
        code = Code,
        region = Region,
        players = Players,
        max_players = MaxPlayers,
        is_public = IsPublic,
        uptime_seconds = UptimeSeconds,
        timer_remaining_seconds = TimerRemainingSeconds,
        reset_in_seconds = ResetInSeconds,
        chat_status = ChatStatus,
        paused = Paused,
        map = Map,
        map_id = MapId,
        lobby_tag = LobbyTag,
        host_name = HostName,
        preferred_region = PreferredRegion,
        preferred_map = PreferredMap,
        preferred_tag = PreferredTag,
        auto_rotate = AutoRotate,
        anti_spam = AntiSpam,
        kicked_count = KickedCount,
        conversion_phase = ConversionPhase,
        batch_drop = BatchDrop,
        batch_trigger = BatchTrigger,
        adaptive_map = AdaptiveMap,
        cold_map = ColdMap,
        process_uptime_seconds = ProcessUptimeSeconds,
        auth_suspected_expired = AuthSuspectedExpired,
        target = new
        {
            code = Target.RoomCode,
            status = Target.Status,
            region = Target.Region,
            players = Target.Players,
            max_players = Target.MaxPlayers
        },
        updated_at = UpdatedAt
    });
}
