namespace LobbyBeacon.Core;

public sealed class SlotRotationPlanner
{
    private readonly Dictionary<int, DateTimeOffset> _remoteJoinTimes = new();
    private DateTimeOffset _lastRotationUtc = DateTimeOffset.MinValue;

    public void RecordJoin(int clientId, DateTimeOffset nowUtc)
    {
        if (clientId <= 0)
            return;
        _remoteJoinTimes.TryAdd(clientId, nowUtc);
    }

    public void RecordLeave(int clientId) => _remoteJoinTimes.Remove(clientId);

    public void PruneMissing(Func<int, bool> isStillPresent)
    {
        if (_remoteJoinTimes.Count == 0)
            return;

        List<int>? stale = null;
        foreach (int id in _remoteJoinTimes.Keys)
        {
            if (!isStillPresent(id))
                (stale ??= new List<int>()).Add(id);
        }

        if (stale is null)
            return;

        foreach (int id in stale)
            _remoteJoinTimes.Remove(id);
    }

    public void Clear()
    {
        _remoteJoinTimes.Clear();
        _lastRotationUtc = DateTimeOffset.MinValue;
    }

    public int TrackedCount => _remoteJoinTimes.Count;

    public int? SelectRotationTarget(
        int totalPlayers,
        int maxPlayers,
        int graceSeconds,
        DateTimeOffset nowUtc,
        double minCooldownBetweenKicksSeconds = 10.0)
    {
        if (_remoteJoinTimes.Count == 0)
            return null;

        if (totalPlayers < Math.Max(2, maxPlayers - 1))
            return null;

        if (_lastRotationUtc != DateTimeOffset.MinValue &&
            (nowUtc - _lastRotationUtc).TotalSeconds < minCooldownBetweenKicksSeconds)
            return null;

        int grace = Math.Max(5, graceSeconds);
        int? oldestId = null;
        DateTimeOffset oldestJoin = DateTimeOffset.MaxValue;

        foreach (var (clientId, joinedAt) in _remoteJoinTimes)
        {
            if ((nowUtc - joinedAt).TotalSeconds < grace)
                continue;

            if (joinedAt < oldestJoin)
            {
                oldestJoin = joinedAt;
                oldestId = clientId;
            }
        }

        if (oldestId.HasValue)
            _lastRotationUtc = nowUtc;

        return oldestId;
    }
}

public static class RehostPolicy
{
    // Exact numeric values from Among Us DisconnectReasons (2026.9.29) kept Unity-free for unit tests.
    private const int ExitGame = 0;
    private const int IncorrectVersion = 5;
    private const int Banned = 6;
    private const int InvalidName = 9;
    private const int Hacking = 10;
    private const int NotAuthorized = 11;
    private const int Destroy = 16;
    private const int MismatchedVersion = 21;
    private const int PlatformLock = 103;
    private const int Sanctions = 112;
    private const int SelfPlatformLock = 114;
    private const int DuplicateConnectionDetected = 115;
    private const int IntentionalLeaving = 208;
    private const int PlatformParentalControlsBlock = 211;
    private const int PlatformUserBlock = 212;
    private const int PlatformFailedToGetUserBlock = 213;

    public static bool ShouldAutoRehost(int disconnectReason) =>
        disconnectReason switch
        {
            ExitGame
            or IntentionalLeaving
            or Destroy
            or Banned
            or Hacking
            or NotAuthorized
            or InvalidName
            or IncorrectVersion
            or MismatchedVersion
            or PlatformLock
            or Sanctions
            or SelfPlatformLock
            or DuplicateConnectionDetected
            or PlatformParentalControlsBlock
            or PlatformUserBlock
            or PlatformFailedToGetUserBlock => false,
            _ => true
        };
}

public sealed class RehostBackoffPlanner
{
    public const int MaxConsecutiveRetries = 5;
    public const double DefaultAttemptTimeoutSeconds = 20.0;

    private readonly Random _random;
    private int _consecutiveFailures;
    private DateTimeOffset? _nextAttemptUtc;
    private DateTimeOffset? _attemptStartedUtc;

    public RehostBackoffPlanner(Random? random = null)
    {
        _random = random ?? new Random();
    }

    public int ConsecutiveRetries => _consecutiveFailures;
    public bool IsPending => _nextAttemptUtc.HasValue;
    public bool IsAttemptInFlight => _attemptStartedUtc.HasValue;

    public bool ScheduleRetry(DateTimeOffset nowUtc)
    {
        if (_nextAttemptUtc.HasValue)
            return true;

        if (_consecutiveFailures >= MaxConsecutiveRetries)
            return false;

        _consecutiveFailures++;
        _attemptStartedUtc = null;
        double delaySeconds = 5.0 + _random.NextDouble() * 5.0; // 5-10s randomized backoff
        _nextAttemptUtc = nowUtc.AddSeconds(delaySeconds);
        return true;
    }

    public bool PollDue(DateTimeOffset nowUtc)
    {
        if (!_nextAttemptUtc.HasValue || nowUtc < _nextAttemptUtc.Value)
            return false;

        _nextAttemptUtc = null;
        _attemptStartedUtc = nowUtc;
        return true;
    }

    public bool IsAttemptTimedOut(DateTimeOffset nowUtc, double timeoutSeconds = DefaultAttemptTimeoutSeconds)
    {
        if (!_attemptStartedUtc.HasValue)
            return false;

        return (nowUtc - _attemptStartedUtc.Value).TotalSeconds >= Math.Max(1.0, timeoutSeconds);
    }

    public bool NotifyAttemptFailed(DateTimeOffset nowUtc)
    {
        _attemptStartedUtc = null;
        return ScheduleRetry(nowUtc);
    }

    public void Reset()
    {
        _consecutiveFailures = 0;
        _nextAttemptUtc = null;
        _attemptStartedUtc = null;
    }

    public void CancelPending()
    {
        _nextAttemptUtc = null;
        _attemptStartedUtc = null;
    }
}

public static class RegionHelper
{
    public static bool IsMismatch(string? beaconRegion, string? publisherRegion)
    {
        if (string.IsNullOrWhiteSpace(beaconRegion) || string.IsNullOrWhiteSpace(publisherRegion))
            return false;

        return !string.Equals(
            NormalizeRegion(beaconRegion),
            NormalizeRegion(publisherRegion),
            StringComparison.OrdinalIgnoreCase);
    }

    public static string NormalizeRegion(string? region)
    {
        if (string.IsNullOrWhiteSpace(region))
            return string.Empty;

        string trimmed = region.Trim();
        return trimmed.ToUpperInvariant() switch
        {
            "NA" or "NORTH AMERICA" => "North America",
            "EU" or "EUROPE" => "Europe",
            "AS" or "ASIA" => "Asia",
            _ => trimmed
        };
    }
}
