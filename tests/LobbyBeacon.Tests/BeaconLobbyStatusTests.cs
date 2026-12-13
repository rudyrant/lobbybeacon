using System.Text.Json;
using LobbyBeacon.Core;
using LobbyBeacon.Sync;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class BeaconLobbyStatusTests
{
    [Fact]
    public void ToJson_ReportsBeaconLobbyAndSyncedTargetSeparately()
    {
        var snapshot = new BeaconLobbyStatus
        {
            State = "open",
            Code = "ABCDEF",
            Region = "North America",
            Players = 3,
            MaxPlayers = 10,
            IsPublic = true,
            UptimeSeconds = 480,
            TimerRemainingSeconds = 122,
            ResetInSeconds = 62,
            ChatStatus = "Free Chat",
            Paused = true,
            Map = "Polus",
            MapId = 2,
            LobbyTag = "Expert",
            HostName = "CODEUVWXYZ",
            PreferredRegion = "Europe",
            PreferredMap = "Polus",
            PreferredTag = "Expert",
            AutoRotate = true,
            AntiSpam = false,
            KickedCount = 4,
            Target = new BeaconState
            {
                RoomCode = "UVWXYZ",
                Status = BeaconStatus.InGame,
                Region = "Europe",
                Players = 12,
                MaxPlayers = 15
            },
            UpdatedAt = 1796688000
        };

        using var actual = JsonDocument.Parse(snapshot.ToJson());
        using var expected = JsonDocument.Parse("""
            {
                "ok": true,
                "mode": "Beacon",
                "state": "open",
                "code": "ABCDEF",
                "region": "North America",
                "players": 3,
                "max_players": 10,
                "is_public": true,
                "uptime_seconds": 480,
                "timer_remaining_seconds": 122,
                "reset_in_seconds": 62,
                "chat_status": "Free Chat",
                "paused": true,
                "map": "Polus",
                "map_id": 2,
                "lobby_tag": "Expert",
                "host_name": "CODEUVWXYZ",
                "preferred_region": "Europe",
                "preferred_map": "Polus",
                "preferred_tag": "Expert",
                "auto_rotate": true,
                "anti_spam": false,
                "kicked_count": 4,
                "conversion_phase": "",
                "batch_drop": false,
                "batch_trigger": 0,
                "adaptive_map": false,
                "cold_map": "",
                "process_uptime_seconds": 0,
                "auth_suspected_expired": false,
                "target": {
                    "code": "UVWXYZ",
                    "status": "InGame",
                    "region": "Europe",
                    "players": 12,
                    "max_players": 15
                },
                "updated_at": 1796688000
            }
            """);
        Assert.True(JsonElement.DeepEquals(expected.RootElement, actual.RootElement), actual.RootElement.GetRawText());
    }

    [Fact]
    public void ToJson_OfflineStatusIncludesNullCountdowns()
    {
        using var json = JsonDocument.Parse(new BeaconLobbyStatus().ToJson());
        JsonElement root = json.RootElement;

        Assert.Equal("offline", root.GetProperty("state").GetString());
        Assert.Equal("", root.GetProperty("code").GetString());
        Assert.Equal(0, root.GetProperty("players").GetInt32());
        Assert.Equal(0, root.GetProperty("uptime_seconds").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("timer_remaining_seconds").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("reset_in_seconds").ValueKind);
    }

    [Fact]
    public void FileStateTransport_ReplacesStatusFileWithSameJson()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"lobbybeacon-status-{Guid.NewGuid():N}");
        string path = Path.Combine(directory, "lobby_state.json");
        try
        {
            Assert.True(FileStateTransport.TryWriteAtomic(path, new BeaconLobbyStatus().ToJson()));

            string json = new BeaconLobbyStatus { State = "open", Code = "ABCDEF" }.ToJson();
            Assert.True(FileStateTransport.TryWriteAtomic(path, json));
            Assert.Equal(json, File.ReadAllText(path));
            Assert.Single(Directory.GetFiles(directory), path);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}
