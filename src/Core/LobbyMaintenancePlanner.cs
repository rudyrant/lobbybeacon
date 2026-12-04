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

public sealed class RehostBackoffPlanner
{
    public const int MaxConsecutiveRetries = 5;

    private readonly Random _random;
    private int _consecutiveFailures;
    private DateTimeOffset? _nextAttemptUtc;

    public RehostBackoffPlanner(Random? random = null)
    {
        _random = random ?? new Random();
    }

    public int ConsecutiveRetries => _consecutiveFailures;
    public bool IsPending => _nextAttemptUtc.HasValue;

    public bool ScheduleRetry(DateTimeOffset nowUtc)
    {
        if (_consecutiveFailures >= MaxConsecutiveRetries)
            return false;

        _consecutiveFailures++;
        double delaySeconds = 5.0 + _random.NextDouble() * 5.0; // 5-10s randomized backoff
        _nextAttemptUtc = nowUtc.AddSeconds(delaySeconds);
        return true;
    }

    public bool PollDue(DateTimeOffset nowUtc)
    {
        if (!_nextAttemptUtc.HasValue || nowUtc < _nextAttemptUtc.Value)
            return false;

        _nextAttemptUtc = null;
        return true;
    }

    public void Reset()
    {
        _consecutiveFailures = 0;
        _nextAttemptUtc = null;
    }

    public void CancelPending() => _nextAttemptUtc = null;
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
