namespace LobbyBeacon.Core;

public enum BeaconCommandKind
{
    None,
    SetCode,
    SetAuto,
    SetStatus,
    Pause,
    Resume,
    SendNow,
    Info,
    ToggleHud,
    Invalid,
    SetRegion,
    SetMap,
    SetTag
}

public readonly record struct ParsedBeaconCommand(
    BeaconCommandKind Kind,
    string? Argument = null,
    string? Error = null);

public static class CommandParser
{
    public static bool IsBeaconCommand(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return false;

        string trimmed = rawText.TrimStart();
        if (!trimmed.StartsWith('/'))
            return false;

        int spaceIdx = trimmed.IndexOf(' ');
        string cmd = (spaceIdx < 0 ? trimmed : trimmed.Substring(0, spaceIdx)).ToLowerInvariant();
        return cmd is "/bcode" or "/bauto" or "/bstatus" or "/bpause" or "/bresume" or "/bpost" or "/bnow" or "/binfo" or "/bhud" or "/bregion" or "/bmap" or "/btag";
    }

    public static ParsedBeaconCommand Parse(string? rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
            return new ParsedBeaconCommand(BeaconCommandKind.None);

        string trimmed = rawText.Trim();
        if (!trimmed.StartsWith('/'))
            return new ParsedBeaconCommand(BeaconCommandKind.None);

        string[] parts = trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string cmd = parts[0].ToLowerInvariant();
        string arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        switch (cmd)
        {
            case "/bcode":
            {
                string? code = RoomCodeValidator.Normalize(arg);
                if (code is null)
                    return new ParsedBeaconCommand(BeaconCommandKind.Invalid, Error: "Usage: /bcode ABCDEF (6 letters A-Z)");
                return new ParsedBeaconCommand(BeaconCommandKind.SetCode, Argument: code);
            }
            case "/bauto":
                return new ParsedBeaconCommand(BeaconCommandKind.SetAuto);
            case "/bstatus":
            {
                string lower = arg.ToLowerInvariant();
                if (lower is not ("open" or "inlobby" or "ingame" or "closed"))
                    return new ParsedBeaconCommand(BeaconCommandKind.Invalid, Error: "Usage: /bstatus open|ingame|closed");
                return new ParsedBeaconCommand(BeaconCommandKind.SetStatus, Argument: BeaconStatus.Normalize(lower));
            }
            case "/bregion":
                return arg.Length == 0
                    ? new ParsedBeaconCommand(BeaconCommandKind.Invalid, Error: "Usage: /bregion <region>")
                    : new ParsedBeaconCommand(BeaconCommandKind.SetRegion, RegionHelper.NormalizeRegion(arg));
            case "/bmap":
                return BeaconLobbyPreferences.TryParseMap(arg, out _, out string map)
                    ? new ParsedBeaconCommand(BeaconCommandKind.SetMap, map)
                    : new ParsedBeaconCommand(BeaconCommandKind.Invalid, Error: "Usage: /bmap Skeld|MiraHQ|Polus|Airship|Fungle");
            case "/btag":
                return arg.Length > 0 && BeaconLobbyPreferences.TryParseLobbyTag(arg, out string tag)
                    ? new ParsedBeaconCommand(BeaconCommandKind.SetTag, tag)
                    : new ParsedBeaconCommand(BeaconCommandKind.Invalid, Error: "Usage: /btag Expert|Serious|Casual|FirstTime|None");
            case "/bpause":
                return new ParsedBeaconCommand(BeaconCommandKind.Pause);
            case "/bresume":
                return new ParsedBeaconCommand(BeaconCommandKind.Resume);
            case "/bpost":
            case "/bnow":
                return new ParsedBeaconCommand(BeaconCommandKind.SendNow);
            case "/binfo":
                return new ParsedBeaconCommand(BeaconCommandKind.Info);
            case "/bhud":
                return new ParsedBeaconCommand(BeaconCommandKind.ToggleHud);
            default:
                return new ParsedBeaconCommand(BeaconCommandKind.None);
        }
    }
}
