namespace LobbyBeacon.Core;

public static class TemplateFormatter
{
    public const string DefaultTemplateOpen =
        "Modded {mod} Lobby OPEN! Code: {code} ({region}) [{players}/{max}] - Vanilla clients welcome!";

    public const string DefaultTemplateInGame =
        "{mod} Lobby IN GAME [{players}/{max}]. Code: {code} ({region}) - Join after match!";

    public const string DefaultTemplateClosed =
        "Setting up next {mod} lobby! New code coming soon - stay tuned!";

    public static string FormatAnnouncement(
        BeaconState state,
        DateTimeOffset nowUtc,
        int staleSeconds,
        bool isManualOverride,
        string templateOpen,
        string templateInGame,
        string templateClosed)
    {
        string effectiveStatus = state.GetEffectiveStatus(nowUtc, staleSeconds, isManualOverride);
        string template = effectiveStatus switch
        {
            BeaconStatus.InLobby => string.IsNullOrWhiteSpace(templateOpen) ? DefaultTemplateOpen : templateOpen,
            BeaconStatus.InGame => string.IsNullOrWhiteSpace(templateInGame) ? DefaultTemplateInGame : templateInGame,
            _ => string.IsNullOrWhiteSpace(templateClosed) ? DefaultTemplateClosed : templateClosed
        };

        string code = state.HasValidRoomCode ? state.RoomCode : "------";
        string region = string.IsNullOrWhiteSpace(state.Region) ? "Unknown" : state.Region;
        string mod = string.IsNullOrWhiteSpace(state.ModName) ? "EHR" : state.ModName;
        string map = string.IsNullOrWhiteSpace(state.Map) ? "Unknown" : state.Map;

        string expanded = template
            .Replace("{mod}", mod, StringComparison.OrdinalIgnoreCase)
            .Replace("{code}", code, StringComparison.OrdinalIgnoreCase)
            .Replace("{region}", region, StringComparison.OrdinalIgnoreCase)
            .Replace("{players}", state.Players.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{max}", state.MaxPlayers.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{map}", map, StringComparison.OrdinalIgnoreCase);

        return ChatSanitizer.SanitizeAndTruncate(expanded, ChatSanitizer.MaxAmongUsChatLength);
    }

    public static string FormatInviteString(BeaconState state)
    {
        string mod = string.IsNullOrWhiteSpace(state.ModName) ? "EHR" : state.ModName;
        string code = state.HasValidRoomCode ? state.RoomCode : "------";
        string region = string.IsNullOrWhiteSpace(state.Region) ? "Unknown" : state.Region;
        return $"{mod} Modded Lobby | Code: {code} ({region})";
    }
}
