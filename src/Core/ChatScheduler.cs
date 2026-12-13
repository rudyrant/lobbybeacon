namespace LobbyBeacon.Core;

public static class AutoChatPolicy
{
    public const int DefaultMinPlayers = 5;

    public static bool MeetsPlayerThreshold(int playerCount, int minPlayers) =>
        playerCount >= Math.Max(1, minPlayers);
}

public sealed class ChatRateLimiter
{
    public const double HardMinIntervalSeconds = 4.5;

    private readonly List<(string Message, bool IsAutomated)> _queue = new();
    private double _minIntervalSeconds;
    private DateTimeOffset _lastSentUtc = DateTimeOffset.MinValue;

    public ChatRateLimiter(double configuredIntervalSeconds)
    {
        _minIntervalSeconds = Math.Max(HardMinIntervalSeconds, configuredIntervalSeconds);
    }

    public double MinIntervalSeconds => _minIntervalSeconds;
    public int PendingCount => _queue.Count;
    public DateTimeOffset LastSentUtc => _lastSentUtc;

    public void UpdateMinInterval(double configuredIntervalSeconds)
    {
        _minIntervalSeconds = Math.Max(HardMinIntervalSeconds, configuredIntervalSeconds);
    }

    public bool Enqueue(string? rawMessage) => Enqueue(rawMessage, isAutomated: false);

    public bool Enqueue(string? rawMessage, bool isAutomated)
    {
        string sanitized = ChatSanitizer.SanitizeAndTruncate(rawMessage);
        if (string.IsNullOrEmpty(sanitized))
            return false;

        int existingIndex = _queue.FindIndex(entry => entry.Message == sanitized);
        if (existingIndex >= 0)
        {
            if (!isAutomated)
                _queue[existingIndex] = (sanitized, false);
            return false;
        }

        _queue.Add((sanitized, isAutomated));
        return true;
    }

    public void Clear() => _queue.Clear();

    public void DropAutomatedMessages() => _queue.RemoveAll(entry => entry.IsAutomated);

    public double RemainingCooldownSeconds(DateTimeOffset nowUtc)
    {
        if (_lastSentUtc == DateTimeOffset.MinValue)
            return 0;
        double elapsed = (nowUtc - _lastSentUtc).TotalSeconds;
        return Math.Max(0, _minIntervalSeconds - elapsed);
    }

    public bool TryDequeue(DateTimeOffset nowUtc, out string message)
    {
        message = string.Empty;
        if (_queue.Count == 0)
            return false;

        if (RemainingCooldownSeconds(nowUtc) > 0)
            return false;

        message = _queue[0].Message;
        _queue.RemoveAt(0);
        _lastSentUtc = nowUtc;
        return true;
    }
}

public sealed class JoinBurstDebouncer
{
    private double _delaySeconds;
    private DateTimeOffset? _dueUtc;
    private int _coalescedJoins;

    public JoinBurstDebouncer(double delaySeconds = 3.5)
    {
        _delaySeconds = Math.Max(0.5, delaySeconds);
    }

    public double DelaySeconds => _delaySeconds;
    public bool IsPending => _dueUtc.HasValue;
    public int CoalescedJoins => _coalescedJoins;

    public void UpdateDelay(double delaySeconds)
    {
        _delaySeconds = Math.Max(0.5, delaySeconds);
    }

    public void NotifyJoin(DateTimeOffset nowUtc)
    {
        _coalescedJoins++;
        _dueUtc = nowUtc.AddSeconds(_delaySeconds);
    }

    public void Cancel()
    {
        _dueUtc = null;
        _coalescedJoins = 0;
    }

    public bool PollDue(DateTimeOffset nowUtc)
    {
        if (!_dueUtc.HasValue || nowUtc < _dueUtc.Value)
            return false;

        _dueUtc = null;
        _coalescedJoins = 0;
        return true;
    }
}

public readonly record struct FreeChatCheckResult(
    bool CanSendFreeChat,
    string ShortStatus,
    string? BlockReason);

public static class FreeChatGuard
{
    public const int ModeFreeChatOrQuickChat = 1;
    public const int ModeQuickChatOnly = 2;

    public static FreeChatCheckResult Evaluate(
        bool? accountFreeChatAllowed,
        int? settingsChatMode,
        int? serverChatMode)
    {
        if (accountFreeChatAllowed == false)
        {
            return new FreeChatCheckResult(
                false,
                "BLOCKED (Account)",
                "FREE CHAT BLOCKED: Account does not allow Free Chat (IsFreechatAllowed=False).");
        }

        if (serverChatMode == ModeQuickChatOnly)
        {
            return new FreeChatCheckResult(
                false,
                "BLOCKED (Lobby=QuickChat)",
                "FREE CHAT BLOCKED: Lobby is Quick-Chat-Only (Srv=2). Set Settings > Data > Chat Type to Free or Quick Chat, then recreate lobby.");
        }

        if (settingsChatMode == ModeQuickChatOnly)
        {
            return new FreeChatCheckResult(
                false,
                "BLOCKED (Settings=QuickChat)",
                "FREE CHAT BLOCKED: Settings > Data > Chat Type is Quick Chat Only. Switch to Free or Quick Chat, then recreate lobby.");
        }

        string srvTag = serverChatMode.HasValue && serverChatMode.Value > 0 ? $"Srv:{serverChatMode.Value}" : "Srv:-";
        string setTag = settingsChatMode == ModeFreeChatOrQuickChat
            ? "Free"
            : settingsChatMode.HasValue
                ? $"Mode:{settingsChatMode.Value}"
                : "Unknown";
        return new FreeChatCheckResult(true, $"{setTag} ({srvTag})", null);
    }
}
