using System.Text.RegularExpressions;

namespace LobbyBeacon.Core;

public static class HostNameFormatter
{
    private const int MaxNameLength = 10;
    private const int RoomCodeLength = 6;

    public static string FormatHostName(
        BeaconState state,
        DateTimeOffset nowUtc,
        int staleSeconds,
        bool isManualOverride,
        string prefix = "CODE",
        string fallbackName = "READ CHAT")
    {
        if (state.HasValidRoomCode && state.GetEffectiveStatus(nowUtc, staleSeconds, isManualOverride) != BeaconStatus.Closed)
            return Sanitize(prefix, MaxNameLength - RoomCodeLength) + Sanitize(state.RoomCode, RoomCodeLength);

        string fallback = Sanitize(fallbackName, MaxNameLength);
        return fallback.Length == 0 ? "READ CHAT" : fallback;
    }

    private static string Sanitize(string? value, int maxLength)
    {
        string clean = Regex.Replace(value ?? "", @"[^A-Za-z0-9\s]", "");
        clean = Regex.Replace(clean, @"\s+", " ").Trim();
        return clean.Length <= maxLength ? clean : clean[..maxLength].TrimEnd();
    }
}
