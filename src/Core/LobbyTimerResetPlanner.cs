namespace LobbyBeacon.Core;

internal sealed class LobbyTimerResetPlanner
{
    private const int ResetAtRemainingSeconds = 60;

    private long? _lobbyStartedAtMilliseconds;
    private bool _timerResetAttemptedForLobby;

    public bool CanAttempt => _lobbyStartedAtMilliseconds.HasValue && !_timerResetAttemptedForLobby;
    public bool PendingEndGame { get; private set; }

    public void OnLobbyStart(long nowMilliseconds)
    {
        _lobbyStartedAtMilliseconds = nowMilliseconds;
        _timerResetAttemptedForLobby = false;
        PendingEndGame = false;
    }

    public void OnDisconnected()
    {
        _lobbyStartedAtMilliseconds = null;
        PendingEndGame = false;
    }

    public double ElapsedSeconds(long nowMilliseconds) =>
        _lobbyStartedAtMilliseconds is long startedAt ? (nowMilliseconds - startedAt) / 1000d : 0;

    public int SecondsUntilReset(int? remainingSeconds, int elapsedThresholdSeconds, long nowMilliseconds)
    {
        if (_timerResetAttemptedForLobby)
            return 0;

        if (remainingSeconds is int remaining)
            return remaining > ResetAtRemainingSeconds ? remaining - ResetAtRemainingSeconds : 0;

        return (int)Math.Ceiling(Math.Max(0, elapsedThresholdSeconds - ElapsedSeconds(nowMilliseconds)));
    }

    public bool TryStart(bool enabled, int? remainingSeconds, int elapsedThresholdSeconds, long nowMilliseconds)
    {
        if (!enabled || !CanAttempt)
            return false;

        bool isDue = remainingSeconds is int remaining
            ? remaining > 0 && remaining <= ResetAtRemainingSeconds
            : ElapsedSeconds(nowMilliseconds) >= elapsedThresholdSeconds;
        if (!isDue)
            return false;

        _timerResetAttemptedForLobby = true;
        PendingEndGame = true;
        return true;
    }

    public void ClearPendingEndGame() => PendingEndGame = false;
}
