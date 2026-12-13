using System.Text.Json;
using System.Text.Json.Serialization;

namespace LobbyBeacon.Core;

public static class BeaconLobbyPreferences
{
    public static bool TryParseMap(string? raw, out byte mapId, out string canonicalName)
    {
        int parsed = raw?.Trim().ToLowerInvariant() switch
        {
            "skeld" or "the skeld" or "0" => 0,
            "mira" or "mira hq" or "mirahq" or "1" => 1,
            "polus" or "2" => 2,
            "airship" or "the airship" or "4" => 4,
            "fungle" or "the fungle" or "5" => 5,
            _ => -1
        };
        mapId = parsed < 0 ? default : (byte)parsed;
        canonicalName = parsed < 0 ? "" : GetMapName(mapId);
        return parsed >= 0;
    }

    public static string GetMapName(byte mapId) => mapId switch
    {
        0 => "Skeld",
        1 => "MiraHQ",
        2 => "Polus",
        4 => "Airship",
        5 => "Fungle",
        _ => "Unknown"
    };

    public static bool TryParseLobbyTag(string? raw, out string canonicalTag)
    {
        canonicalTag = raw?.Trim().ToLowerInvariant() switch
        {
            "expert" => "Expert",
            "serious" => "Serious",
            "casual" => "Casual",
            "firsttime" or "first time" or "beginner" => "FirstTime",
            "" or "none" => "None",
            _ => ""
        };
        return canonicalTag.Length != 0;
    }
}

public sealed record BeaconConfigUpdateRequest
{
    [JsonPropertyName("region")]
    public string? Region { get; init; }

    [JsonPropertyName("map")]
    public string? Map { get; init; }

    [JsonPropertyName("tag")]
    public string? Tag { get; init; }

    [JsonPropertyName("rehost")]
    public bool? Rehost { get; init; }

    [JsonPropertyName("auto_rotate")]
    public bool? AutoRotate { get; init; }

    [JsonPropertyName("rotate_min_players")]
    public int? RotateMinPlayers { get; init; }

    [JsonPropertyName("min_players_for_chat")]
    public int? MinPlayersForChat { get; init; }

    [JsonPropertyName("sync_host_name")]
    public bool? SyncHostName { get; init; }

    [JsonPropertyName("anti_spam")]
    public bool? AntiSpam { get; init; }

    [JsonPropertyName("batch_drop")]
    public bool? BatchDrop { get; init; }

    [JsonPropertyName("batch_trigger")]
    public int? BatchTrigger { get; init; }

    [JsonPropertyName("adaptive_map")]
    public bool? AdaptiveMap { get; init; }

    [JsonPropertyName("cold_map")]
    public string? ColdMap { get; init; }

    public static bool TryParse(string json, out BeaconConfigUpdateRequest request, out string error)
    {
        request = new();
        error = "";
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "Expected a JSON object.";
                return false;
            }

            var parsed = new BeaconConfigUpdateRequest();
            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                JsonElement value = property.Value;
                switch (property.Name)
                {
                    case "map":
                        string? map = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                        if (!BeaconLobbyPreferences.TryParseMap(map, out _, out string canonicalMap))
                        {
                            error = "Invalid map. Choose Skeld, MiraHQ, Polus, Airship, Fungle, or its numeric ID.";
                            return false;
                        }
                        parsed = parsed with { Map = canonicalMap };
                        break;
                    case "cold_map":
                        string? coldMap = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
                        if (!BeaconLobbyPreferences.TryParseMap(coldMap, out _, out string canonicalColdMap))
                        {
                            error = "Invalid cold_map. Choose Skeld, MiraHQ, Polus, Airship, Fungle, or its numeric ID.";
                            return false;
                        }
                        parsed = parsed with { ColdMap = canonicalColdMap };
                        break;
                    case "tag":
                        string? tag = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                        if (!BeaconLobbyPreferences.TryParseLobbyTag(tag, out string canonicalTag))
                        {
                            error = "Invalid tag. Choose Expert, Serious, Casual, FirstTime, or None.";
                            return false;
                        }
                        parsed = parsed with { Tag = canonicalTag };
                        break;
                    default:
                        try
                        {
                            parsed = property.Name switch
                            {
                                "region" => parsed with { Region = RegionHelper.NormalizeRegion(value.GetString() ?? throw new InvalidOperationException()) },
                                "rehost" => parsed with { Rehost = value.GetBoolean() },
                                "auto_rotate" => parsed with { AutoRotate = value.GetBoolean() },
                                "rotate_min_players" => parsed with { RotateMinPlayers = value.GetInt32() },
                                "min_players_for_chat" => parsed with { MinPlayersForChat = value.GetInt32() },
                                "sync_host_name" => parsed with { SyncHostName = value.GetBoolean() },
                                "anti_spam" => parsed with { AntiSpam = value.GetBoolean() },
                                "batch_drop" => parsed with { BatchDrop = value.GetBoolean() },
                                "batch_trigger" => parsed with { BatchTrigger = Math.Clamp(value.GetInt32(), 2, 15) },
                                "adaptive_map" => parsed with { AdaptiveMap = value.GetBoolean() },
                                _ => parsed
                            };
                        }
                        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
                        {
                            error = $"Invalid value for '{property.Name}'.";
                            return false;
                        }
                        break;
                }
            }

            request = parsed;
            return true;
        }
        catch (JsonException)
        {
            error = "Invalid JSON.";
            return false;
        }
    }
}
