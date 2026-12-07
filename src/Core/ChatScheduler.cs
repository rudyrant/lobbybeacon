namespace LobbyBeacon.Core;

public sealed class ChatRateLimiter
{
    public const double HardMinIntervalSeconds = 3.2;

    private readonly Queue<string> _queue = new();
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

    public bool Enqueue(string? rawMessage)
    {
        string sanitized = ChatSanitizer.SanitizeAndTruncate(rawMessage);
        if (string.IsNullOrEmpty(sanitized))
            return false;

        if (_queue.Contains(sanitized))
            return false;

        _queue.Enqueue(sanitized);
        return true;
    }

    public void Clear() => _queue.Clear();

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

        message = _queue.Dequeue();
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
