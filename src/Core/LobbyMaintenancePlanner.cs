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
        double minCooldownBetweenKicksSeconds = 10.0,
        int? rotateMinPlayers = null)
    {
        if (_remoteJoinTimes.Count == 0)
            return null;

        int defaultThreshold = Math.Max(2, maxPlayers - 1);
        int threshold = Math.Clamp(rotateMinPlayers ?? defaultThreshold, 2, defaultThreshold);
        if (totalPlayers < threshold)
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
    internal const int ExitGame = 0;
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
        disconnectReason is not (ExitGame or IntentionalLeaving or Destroy) && !IsTerminal(disconnectReason);

    public static bool IsTerminal(int disconnectReason) =>
        disconnectReason switch
        {
            Banned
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
            or PlatformFailedToGetUserBlock => true,
            _ => false
        };
}

public enum LobbyHostAttempt
{
    Startup,
    Rehost
}

public sealed class LobbyHostingPlanner
{
    private const int StartupSettleSeconds = 6;
    private const int InitialRehostRetries = 5;
    private const int PeriodicRetrySeconds = 60;
    private const int AttemptTimeoutSeconds = 20;

    private readonly Random _random;
    private int _retryCount;
    private bool _hosting;
    private bool _waitingForIntentionalDisconnect;
    private DateTimeOffset? _startupReadySinceUtc;
    private DateTimeOffset? _attemptStartedUtc;

    public LobbyHostingPlanner(Random? random = null)
    {
        _random = random ?? new Random();
    }

    public bool StartupPending { get; private set; } = true;
    public bool IsIntentionalRehost { get; private set; }
    public int ConsecutiveTimeouts { get; private set; }
    public bool IsAuthSuspectedExpired => ConsecutiveTimeouts >= 2;
    public LobbyHostAttempt? Action { get; private set; }
    public DateTimeOffset? NextAttemptUtc { get; private set; }

    public void OnLobbyHosted()
    {
        _hosting = true;
        StartupPending = false;
        ConsecutiveTimeouts = 0;
        ClearAttempts();
    }

    public bool RequestIntentionalRehost(DateTimeOffset nowUtc, bool? waitForDisconnect = null)
    {
        if (IsIntentionalRehost)
            return false;

        StartupPending = false;
        ClearAttempts();
        IsIntentionalRehost = true;
        Action = LobbyHostAttempt.Rehost;
        _waitingForIntentionalDisconnect = waitForDisconnect ?? _hosting;
        NextAttemptUtc = _waitingForIntentionalDisconnect ? null : nowUtc;
        return true;
    }

    public void OnDisconnected(DateTimeOffset nowUtc, int reason, bool wasHosting, bool autoRehostEnabled)
    {
        _hosting = false;
        if (IsIntentionalRehost && reason == RehostPolicy.ExitGame && !_attemptStartedUtc.HasValue)
        {
            NextAttemptUtc = nowUtc.AddSeconds(1.5);
            _waitingForIntentionalDisconnect = false;
            return;
        }
        _waitingForIntentionalDisconnect = false;

        if (RehostPolicy.IsTerminal(reason) ||
            ((wasHosting || Action.HasValue) && !RehostPolicy.ShouldAutoRehost(reason)))
        {
            StartupPending = false;
            ClearAttempts();
            return;
        }

        if (autoRehostEnabled && wasHosting)
            Action = LobbyHostAttempt.Rehost;

        if (Action == LobbyHostAttempt.Startup || ((autoRehostEnabled || IsIntentionalRehost) && Action == LobbyHostAttempt.Rehost))
            ScheduleRetry(nowUtc);
    }

    public void CancelDisabledAttempts(bool autoHostEnabled, bool autoRehostEnabled)
    {
        if ((Action == LobbyHostAttempt.Startup && !autoHostEnabled) ||
            (Action == LobbyHostAttempt.Rehost && !autoRehostEnabled && !IsIntentionalRehost))
            ClearAttempts();
    }

    public LobbyHostAttempt? PollDue(DateTimeOffset nowUtc, bool startupReady, bool rehostReady)
    {
        _startupReadySinceUtc = startupReady ? _startupReadySinceUtc ?? nowUtc : null;

        if (_waitingForIntentionalDisconnect)
        {
            if (!rehostReady)
                return null;

            _hosting = false;
            _waitingForIntentionalDisconnect = false;
            NextAttemptUtc = nowUtc.AddSeconds(1.5);
            return null;
        }

        if (_attemptStartedUtc.HasValue || (NextAttemptUtc is DateTimeOffset due && nowUtc < due))
            return null;

        if (Action == LobbyHostAttempt.Rehost)
        {
            if (!rehostReady)
                return null;
        }
        else
        {
            if (!StartupPending || _startupReadySinceUtc is not DateTimeOffset readySince ||
                nowUtc < readySince.AddSeconds(StartupSettleSeconds))
                return null;

            Action = LobbyHostAttempt.Startup;
        }

        NextAttemptUtc = null;
        _attemptStartedUtc = nowUtc;
        return Action;
    }

    public bool IsAttemptTimedOut(DateTimeOffset nowUtc) =>
        _attemptStartedUtc is DateTimeOffset started && nowUtc >= started.AddSeconds(AttemptTimeoutSeconds);

    public void ScheduleRetry(DateTimeOffset nowUtc, bool isTimeout = false)
    {
        if (!Action.HasValue || NextAttemptUtc.HasValue)
            return;

        if (isTimeout)
            ConsecutiveTimeouts++;

        double delaySeconds = PeriodicRetrySeconds;
        if (Action == LobbyHostAttempt.Startup && _retryCount < 3)
            delaySeconds = 10 * ++_retryCount;
        else if (Action == LobbyHostAttempt.Rehost && _retryCount < InitialRehostRetries)
        {
            _retryCount++;
            delaySeconds = 5.0 + _random.NextDouble() * 5.0;
        }

        _attemptStartedUtc = null;
        NextAttemptUtc = nowUtc.AddSeconds(delaySeconds);
    }

    private void ClearAttempts()
    {
        IsIntentionalRehost = false;
        _waitingForIntentionalDisconnect = false;
        Action = null;
        NextAttemptUtc = null;
        _retryCount = 0;
        _startupReadySinceUtc = null;
        _attemptStartedUtc = null;
    }
}

public static class RegionHelper
{
    public static bool MatchesPreference(string? regionName, string? preferredRegion) =>
        !string.IsNullOrWhiteSpace(preferredRegion) &&
        regionName?.Contains(preferredRegion.Trim(), StringComparison.OrdinalIgnoreCase) == true;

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
