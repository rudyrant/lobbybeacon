namespace LobbyBeacon.Core;

public static class TemplateFormatter
{
    public const string DefaultTemplateOpen =
        "NOT STARTING! Leave & join MOD code: {code} ({players}/{max})";

    public const string DefaultTemplateOpenCold =
        "NOT STARTING! Leave & join MOD code: {code}";

    public const string DefaultTemplateBatchDrop =
        "MOVING NOW! Leave & join MOD code: {code}";

    public const string DefaultTemplateInGame =
        "Mod game active! Leave & join code: {code} ({players}/{max})";

    public const string DefaultTemplateInGameCold =
        "Mod game active! Leave & join code: {code}";

    public const string DefaultTemplateClosed =
        "Setting up next {mod} lobby! New code soon!";

    public static string FormatAnnouncement(
        BeaconState state,
        DateTimeOffset nowUtc,
        int staleSeconds,
        bool isManualOverride,
        string templateOpen,
        string templateInGame,
        string templateClosed,
        bool hidePlayerCount = false,
        bool useBatchDropTemplate = false,
        string? templateBatchDrop = null)
    {
        string effectiveStatus = state.GetEffectiveStatus(nowUtc, staleSeconds, isManualOverride);
        string template;
        if (useBatchDropTemplate && effectiveStatus != BeaconStatus.Closed)
        {
            template = string.IsNullOrWhiteSpace(templateBatchDrop)
                ? DefaultTemplateBatchDrop
                : templateBatchDrop;
        }
        else
        {
            template = effectiveStatus switch
            {
                BeaconStatus.InLobby => hidePlayerCount
                    ? StripPlayerCountTokens(string.IsNullOrWhiteSpace(templateOpen) ? DefaultTemplateOpenCold : templateOpen, DefaultTemplateOpenCold)
                    : string.IsNullOrWhiteSpace(templateOpen) ? DefaultTemplateOpen : templateOpen,
                BeaconStatus.InGame => hidePlayerCount
                    ? StripPlayerCountTokens(string.IsNullOrWhiteSpace(templateInGame) ? DefaultTemplateInGameCold : templateInGame, DefaultTemplateInGameCold)
                    : string.IsNullOrWhiteSpace(templateInGame) ? DefaultTemplateInGame : templateInGame,
                _ => string.IsNullOrWhiteSpace(templateClosed) ? DefaultTemplateClosed : templateClosed
            };
        }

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

    private static string StripPlayerCountTokens(string template, string fallback)
    {
        string stripped = template
            .Replace("({players}/{max})", "", StringComparison.OrdinalIgnoreCase)
            .Replace("{players}/{max}", "", StringComparison.OrdinalIgnoreCase)
            .Trim();
        return string.IsNullOrWhiteSpace(stripped) ? fallback : stripped;
    }

    public static string FormatInviteString(BeaconState state)
    {
        string mod = string.IsNullOrWhiteSpace(state.ModName) ? "EHR" : state.ModName;
        string code = state.HasValidRoomCode ? state.RoomCode : "------";
        string region = string.IsNullOrWhiteSpace(state.Region) ? "Unknown" : state.Region;
        return $"{mod} Modded Lobby | Code: {code} ({region})";
    }
}
