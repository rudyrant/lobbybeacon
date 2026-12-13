using LobbyBeacon.Core;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class LobbyPreferencesTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;

    [Theory]
    [InlineData(BeaconStatus.InLobby, 0, false, "QBMAAF", "CODEQBMAAF")]
    [InlineData(BeaconStatus.InGame, 30, false, "QBMAAF", "CODEQBMAAF")]
    [InlineData(BeaconStatus.InGame, 31, false, "QBMAAF", "READ CHAT")]
    [InlineData(BeaconStatus.InGame, 31, true, "QBMAAF", "CODEQBMAAF")]
    [InlineData(BeaconStatus.Closed, 0, true, "QBMAAF", "READ CHAT")]
    [InlineData(BeaconStatus.InLobby, 0, true, "INVALID", "READ CHAT")]
    public void HostNameUsesEffectiveStatus(string status, int age, bool manual, string code, string expected)
    {
        var state = new BeaconState { Status = status, RoomCode = code, UpdatedUtc = Now.AddSeconds(-age) };
        Assert.Equal(expected, HostNameFormatter.FormatHostName(state, Now, 30, manual));
    }

    [Fact]
    public void HostNameSanitizesAndClampsWithoutLosingRoomCode()
    {
        var state = new BeaconState { Status = BeaconStatus.InLobby, RoomCode = "QBMAAF", UpdatedUtc = Now };
        Assert.Equal("G0QBMAAF", HostNameFormatter.FormatHostName(state, Now, 30, false, prefix: "  G!0🙂  "));
        Assert.Equal("JOINQBMAAF", HostNameFormatter.FormatHostName(state, Now, 30, false, prefix: "JOIN NOW"));
        Assert.Equal("READ THIS1", HostNameFormatter.FormatHostName(new(), Now, 30, false, fallbackName: " RéEAD\t  THIS1234! "));
        Assert.Equal("READ CHAT", HostNameFormatter.FormatHostName(new(), Now, 30, false, fallbackName: " !🙂é "));
    }

    [Theory]
    [InlineData("Skeld", 0, "Skeld")]
    [InlineData(" THE SKELD ", 0, "Skeld")]
    [InlineData("0", 0, "Skeld")]
    [InlineData("mira", 1, "MiraHQ")]
    [InlineData("mira HQ", 1, "MiraHQ")]
    [InlineData("MIRAHQ", 1, "MiraHQ")]
    [InlineData("1", 1, "MiraHQ")]
    [InlineData("polus", 2, "Polus")]
    [InlineData("2", 2, "Polus")]
    [InlineData("Airship", 4, "Airship")]
    [InlineData("the Airship", 4, "Airship")]
    [InlineData("4", 4, "Airship")]
    [InlineData("Fungle", 5, "Fungle")]
    [InlineData("The Fungle", 5, "Fungle")]
    [InlineData("5", 5, "Fungle")]
    public void MapAliasesReturnCanonicalNameAndId(string alias, byte mapId, string name)
    {
        Assert.True(BeaconLobbyPreferences.TryParseMap(alias, out byte actualId, out string actualName));
        Assert.Equal(mapId, actualId);
        Assert.Equal(name, actualName);
        Assert.Equal(name, BeaconLobbyPreferences.GetMapName(mapId));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("6")]
    [InlineData("unknown")]
    public void MapParserRejectsUnknownValues(string? alias) =>
        Assert.False(BeaconLobbyPreferences.TryParseMap(alias, out _, out _));

    [Theory]
    [InlineData("eXpErT", "Expert")]
    [InlineData(" SERIOUS ", "Serious")]
    [InlineData("casual", "Casual")]
    [InlineData("FirstTime", "FirstTime")]
    [InlineData(" first time ", "FirstTime")]
    [InlineData("Beginner", "FirstTime")]
    [InlineData("None", "None")]
    [InlineData("", "None")]
    public void TagAliasesReturnCanonicalName(string alias, string name)
    {
        Assert.True(BeaconLobbyPreferences.TryParseLobbyTag(alias, out string canonical));
        Assert.Equal(name, canonical);
    }

    [Theory]
    [InlineData("{}", null, null)]
    [InlineData("""{"map":"the airship","tag":"beginner"}""", "Airship", "FirstTime")]
    [InlineData("""{"map":0,"tag":""}""", "Skeld", "None")]
    public void ConfigParsesOptionalMapAndTag(string json, string? map, string? tag)
    {
        Assert.True(BeaconConfigUpdateRequest.TryParse(json, out var request, out string error), error);
        Assert.Equal(map, request.Map);
        Assert.Equal(tag, request.Tag);
        Assert.Null(request.Rehost);
        Assert.Null(request.AntiSpam);
    }

    [Fact]
    public void ConfigPreservesExplicitFalseAndIntegerValues()
    {
        const string json = """
            {"region":" eu ","rehost":true,"auto_rotate":false,"rotate_min_players":10,
             "min_players_for_chat":2,"sync_host_name":false,"anti_spam":true}
            """;
        Assert.True(BeaconConfigUpdateRequest.TryParse(json, out var request, out string error), error);
        Assert.Equal("Europe", request.Region);
        Assert.True(request.Rehost);
        Assert.False(request.AutoRotate);
        Assert.Equal(10, request.RotateMinPlayers);
        Assert.Equal(2, request.MinPlayersForChat);
        Assert.False(request.SyncHostName);
        Assert.True(request.AntiSpam);
    }

    [Theory]
    [InlineData("{", "JSON")]
    [InlineData("[]", "object")]
    [InlineData("""{"map":3}""", "map")]
    [InlineData("""{"map":2.0}""", "map")]
    [InlineData("""{"map":null}""", "map")]
    [InlineData("""{"map":"Atlantis"}""", "map")]
    [InlineData("""{"tag":"ranked"}""", "tag")]
    [InlineData("""{"tag":true}""", "tag")]
    [InlineData("""{"tag":null}""", "tag")]
    [InlineData("""{"region":null}""", "region")]
    [InlineData("""{"rehost":"true"}""", "rehost")]
    [InlineData("""{"anti_spam":null}""", "anti_spam")]
    [InlineData("""{"rotate_min_players":1.5}""", "rotate_min_players")]
    [InlineData("""{"min_players_for_chat":2147483648}""", "min_players_for_chat")]
    public void ConfigRejectsMalformedOrInvalidFields(string json, string field)
    {
        Assert.False(BeaconConfigUpdateRequest.TryParse(json, out _, out string error));
        Assert.Contains(field, error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/bregion na", BeaconCommandKind.SetRegion, "North America")]
    [InlineData(" /bregion North America ", BeaconCommandKind.SetRegion, "North America")]
    [InlineData("/BMAP the airship", BeaconCommandKind.SetMap, "Airship")]
    [InlineData("/bmap 5", BeaconCommandKind.SetMap, "Fungle")]
    [InlineData("/btag First Time", BeaconCommandKind.SetTag, "FirstTime")]
    [InlineData("/btag none", BeaconCommandKind.SetTag, "None")]
    public void PreferenceCommandsParseArguments(string command, BeaconCommandKind kind, string argument)
    {
        Assert.True(CommandParser.IsBeaconCommand(command));
        Assert.Equal(new ParsedBeaconCommand(kind, argument), CommandParser.Parse(command));
    }

    [Theory]
    [InlineData("/bregion")]
    [InlineData("/bmap")]
    [InlineData("/bmap 3")]
    [InlineData("/btag")]
    [InlineData("/btag ranked")]
    public void PreferenceCommandsRejectMissingOrUnknownValues(string command)
    {
        Assert.True(CommandParser.IsBeaconCommand(command));
        var parsed = CommandParser.Parse(command);
        Assert.Equal(BeaconCommandKind.Invalid, parsed.Kind);
        Assert.NotEmpty(parsed.Error!);
    }
}
