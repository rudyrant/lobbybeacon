using System.Text;
using System.Text.RegularExpressions;

namespace LobbyBeacon.Core;

public static class RoomCodeValidator
{
    private static readonly Regex CodeRegex = new("^[A-Z]{6}$", RegexOptions.Compiled);

    public static bool IsValid(string? code) =>
        !string.IsNullOrEmpty(code) && CodeRegex.IsMatch(code);

    public static string? Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return null;
        string upper = code.Trim().ToUpperInvariant();
        return IsValid(upper) ? upper : null;
    }
}

public static class ChatSanitizer
{
    public const int MaxAmongUsChatLength = 100;

    public static string SanitizeAndTruncate(string? raw, int maxLength = MaxAmongUsChatLength)
    {
        if (string.IsNullOrEmpty(raw) || maxLength <= 0)
            return string.Empty;

        int cap = Math.Min(maxLength, MaxAmongUsChatLength);
        var sb = new StringBuilder(Math.Min(raw.Length, cap));
        bool lastWasSpace = false;

        foreach (char ch in raw)
        {
            if (ch == '\r' || ch == '\n' || ch == '\t')
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            if (char.IsControl(ch))
                continue;

            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 && !lastWasSpace)
                {
                    sb.Append(' ');
                    lastWasSpace = true;
                }
                continue;
            }

            sb.Append(ch);
            lastWasSpace = false;
        }

        string cleaned = sb.ToString().Trim();
        if (cleaned.Length <= cap)
            return cleaned;

        string cut = cleaned.Substring(0, cap);
        // Avoid splitting a UTF-16 surrogate pair at the boundary.
        if (char.IsHighSurrogate(cut[^1]))
            cut = cut.Substring(0, cut.Length - 1);

        return cut.TrimEnd();
    }
}
