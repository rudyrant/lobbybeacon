using System.Text.Json;
using System.Text.Json.Serialization;

namespace LobbyBeacon.Core;

public static class BeaconStatus
{
    public const string InLobby = "InLobby";
    public const string InGame = "InGame";
    public const string Closed = "Closed";

    public static string Normalize(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return Closed;

        return status.Trim().ToLowerInvariant() switch
        {
            "inlobby" or "open" or "lobby" => InLobby,
            "ingame" or "game" or "playing" => InGame,
            "closed" or "close" or "offline" => Closed,
            _ => Closed
        };
    }
}

public sealed record BeaconState
{
    [JsonPropertyName("roomCode")]
    public string RoomCode { get; init; } = "";

    [JsonPropertyName("region")]
    public string Region { get; init; } = "";

    [JsonPropertyName("status")]
    public string Status { get; init; } = BeaconStatus.Closed;

    [JsonPropertyName("players")]
    public int Players { get; init; }

    [JsonPropertyName("maxPlayers")]
    public int MaxPlayers { get; init; } = 15;

    [JsonPropertyName("map")]
    public string Map { get; init; } = "";

    [JsonPropertyName("modName")]
    public string ModName { get; init; } = "EHR";

    [JsonPropertyName("updatedUtc")]
    public DateTimeOffset UpdatedUtc { get; init; }

    [JsonPropertyName("seq")]
    public long Seq { get; init; }

    public bool HasValidRoomCode => RoomCodeValidator.IsValid(RoomCode);

    public bool IsStale(DateTimeOffset nowUtc, int staleSeconds)
    {
        if (UpdatedUtc == default)
            return true;
        int threshold = Math.Max(1, staleSeconds);
        return (nowUtc - UpdatedUtc).TotalSeconds > threshold;
    }

    public string GetEffectiveStatus(DateTimeOffset nowUtc, int staleSeconds, bool isManualOverride = false)
    {
        string normalized = BeaconStatus.Normalize(Status);
        if (!isManualOverride && IsStale(nowUtc, staleSeconds))
            return BeaconStatus.Closed;
        if (normalized != BeaconStatus.Closed && !HasValidRoomCode)
            return BeaconStatus.Closed;
        return normalized;
    }

    public static bool ShouldAcceptIncoming(BeaconState? current, BeaconState incoming)
    {
        if (current is null || current.UpdatedUtc == default)
            return true;

        if (incoming.UpdatedUtc == default)
            return false;

        if (incoming.UpdatedUtc > current.UpdatedUtc)
            return true;

        if (incoming.UpdatedUtc < current.UpdatedUtc)
            return false;

        return incoming.Seq > current.Seq;
    }
}

public static class BeaconStateJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public static string Serialize(BeaconState state) =>
        JsonSerializer.Serialize(state, Options);

    public static bool TryDeserialize(string? json, out BeaconState? state)
    {
        state = null;
        if (string.IsNullOrWhiteSpace(json))
            return false;

        try
        {
            var parsed = JsonSerializer.Deserialize<BeaconState>(json, Options);
            if (parsed is null)
                return false;

            string code = RoomCodeValidator.Normalize(parsed.RoomCode) ?? "";
            state = parsed with
            {
                RoomCode = code,
                Region = parsed.Region?.Trim() ?? "",
                Status = BeaconStatus.Normalize(parsed.Status),
                Players = Math.Max(0, parsed.Players),
                MaxPlayers = Math.Max(1, parsed.MaxPlayers),
                Map = parsed.Map?.Trim() ?? "",
                ModName = string.IsNullOrWhiteSpace(parsed.ModName) ? "EHR" : parsed.ModName.Trim()
            };
            return true;
        }
        catch
        {
            return false;
        }
    }
}
