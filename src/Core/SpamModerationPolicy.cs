using System.Text;

namespace LobbyBeacon.Core;

public enum ModerationAction
{
    None,
    ReactiveBump,
    Kick,
    Ban
}

public readonly record struct ModerationDecision(ModerationAction Action, bool ShouldBumpCode, string Reason);

public sealed class SpamModerationPolicy
{
    private static readonly string[] Insults = NormalizePatterns(
        "stupid", "idiot", "dumb", "dumbass", "moron", "retard", "trash", "loser", "stfu", "shut up",
        "wtf", "fuck", "bitch", "asshole", "braindead", "clown", "afk host", "bad host", "trash host", "sucks");

    private static readonly string[] StartSpam = NormalizePatterns(
        "start", "strt", "stat", "stert", "go", "begin", "hurry", "faster", "press start", "hit start",
        "click start", "start game", "start now", "start it", "start bro", "host start", "pls start",
        "plz start", "start pls", "start plz", "start already");

    private static readonly string[] RedirectTerms = { "code", "join", "how", "mod" };

    private readonly Dictionary<int, int> _strikes = new();
    private readonly HashSet<string> _kickedIdentities = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset? _lastBumpUtc;

    public int KickedCount { get; private set; }

    public ModerationDecision Evaluate(
        int clientId,
        string? identityKey,
        string? message,
        DateTimeOffset nowUtc,
        int kickStrikes,
        bool kickInsultsImmediately,
        bool banOnRejoin,
        double reactiveCooldownSeconds,
        bool moderateStartSpam = true)
    {
        if (string.IsNullOrWhiteSpace(message))
            return new(ModerationAction.None, false, "");

        string normalized = $" {NormalizeMessage(message)} ";
        bool insult = ContainsPattern(normalized, Insults);
        bool startSpam = moderateStartSpam &&
            message.Length <= 32 &&
            !RedirectTerms.Any(term => normalized.Contains(term, StringComparison.Ordinal)) &&
            ContainsPattern(normalized, StartSpam);
        if (!insult && !startSpam)
            return new(ModerationAction.None, false, "");

        string? identity = identityKey?.Trim();
        if (banOnRejoin && !string.IsNullOrEmpty(identity) && _kickedIdentities.Contains(identity))
            return RemovePlayer(ModerationAction.Ban, identity, false, "Repeated spam or abuse after a kick");

        if (insult && kickInsultsImmediately)
            return RemovePlayer(ModerationAction.Kick, identity, false, "Abusive chat");

        if (!startSpam)
            return new(ModerationAction.None, false, "");

        int strikes = _strikes.GetValueOrDefault(clientId) + 1;
        _strikes[clientId] = strikes;
        bool shouldBump = !_lastBumpUtc.HasValue ||
            (nowUtc - _lastBumpUtc.Value).TotalSeconds >= Math.Max(0, reactiveCooldownSeconds);
        if (shouldBump)
            _lastBumpUtc = nowUtc;

        string reason = $"Start spam (strike {strikes})";
        if (strikes >= Math.Max(1, kickStrikes))
            return RemovePlayer(ModerationAction.Kick, identity, shouldBump, reason);

        return new(shouldBump ? ModerationAction.ReactiveBump : ModerationAction.None, shouldBump, reason);
    }

    public void ClearClient(int clientId) => _strikes.Remove(clientId);

    public void ResetForNewLobby()
    {
        _strikes.Clear();
        _kickedIdentities.Clear();
        _lastBumpUtc = null;
    }

    private ModerationDecision RemovePlayer(ModerationAction action, string? identity, bool shouldBump, string reason)
    {
        if (!string.IsNullOrEmpty(identity))
            _kickedIdentities.Add(identity);
        KickedCount++;
        return new(action, shouldBump, reason);
    }

    private static string[] NormalizePatterns(params string[] patterns) =>
        patterns.Select(pattern => $" {NormalizeMessage(pattern)} ").ToArray();

    private static bool ContainsPattern(string normalized, string[] patterns) =>
        patterns.Any(pattern => normalized.Contains(pattern, StringComparison.Ordinal));

    private static string NormalizeMessage(string message)
    {
        var result = new StringBuilder(message.Length);
        char previous = ' ';
        foreach (char raw in message)
        {
            char current = char.IsLetterOrDigit(raw) ? char.ToLowerInvariant(raw) : ' ';
            if (current != previous || char.IsDigit(current))
                result.Append(current);
            previous = current;
        }
        return result.ToString().TrimEnd();
    }
}
