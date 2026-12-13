using LobbyBeacon.Core;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class LobbyTimerResetPlannerTests
{
    private const int DefaultElapsedThreshold = 540;
    private const long LobbyStart = 10_000;

    [Theory]
    [InlineData(61, false)]
    [InlineData(60, true)]
    [InlineData(1, true)]
    [InlineData(0, false)]
    [InlineData(-1, false)]
    public void LiveCountdownTriggersWithOneToSixtySecondsRemaining(int remainingSeconds, bool expected)
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);

        Assert.Equal(expected, planner.TryStart(true, remainingSeconds, DefaultElapsedThreshold, LobbyStart + 30_000));
        Assert.Equal(expected, planner.PendingEndGame);
    }

    [Fact]
    public void LiveCountdownTakesPriorityOverElapsedThreshold()
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);

        Assert.False(planner.TryStart(true, 61, DefaultElapsedThreshold, LobbyStart + 540_000));
        Assert.True(planner.TryStart(true, 60, DefaultElapsedThreshold, LobbyStart + 541_000));
    }

    [Fact]
    public void SecondsUntilResetMatchesLiveAndFallbackThresholds()
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);
        long now = LobbyStart + 539_500;

        Assert.Equal(2, planner.SecondsUntilReset(62, DefaultElapsedThreshold, now));
        Assert.Equal(1, planner.SecondsUntilReset(null, DefaultElapsedThreshold, now));
        Assert.Equal(0, planner.SecondsUntilReset(60, DefaultElapsedThreshold, now));
        Assert.True(planner.TryStart(true, 60, DefaultElapsedThreshold, now));
        Assert.Equal(0, planner.SecondsUntilReset(null, DefaultElapsedThreshold, now));
    }

    [Theory]
    [InlineData(540, 539_999, false)]
    [InlineData(540, 540_000, true)]
    [InlineData(540, 540_001, true)]
    [InlineData(500, 500_000, true)]
    public void MissingCountdownUsesConfiguredElapsedThreshold(int threshold, long elapsedMilliseconds, bool expected)
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);

        Assert.Equal(expected, planner.TryStart(true, null, threshold, LobbyStart + elapsedMilliseconds));
        Assert.Equal(expected, planner.PendingEndGame);
    }

    [Fact]
    public void AttemptStaysLatchedAfterTheMatchIsEnded()
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);

        Assert.True(planner.TryStart(true, 60, DefaultElapsedThreshold, LobbyStart));
        Assert.False(planner.TryStart(true, 59, DefaultElapsedThreshold, LobbyStart + 1_000));

        planner.ClearPendingEndGame();

        Assert.False(planner.PendingEndGame);
        Assert.False(planner.TryStart(true, null, DefaultElapsedThreshold, LobbyStart + 540_000));
    }

    [Fact]
    public void NewLobbyClearsPendingEndGameAndRestartsElapsedClock()
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);
        long nextLobbyStart = LobbyStart + 550_000;

        Assert.True(planner.TryStart(true, null, DefaultElapsedThreshold, LobbyStart + 540_000));
        planner.OnLobbyStart(nextLobbyStart);

        Assert.False(planner.PendingEndGame);
        Assert.Equal(0, planner.ElapsedSeconds(nextLobbyStart));
        Assert.False(planner.TryStart(true, null, DefaultElapsedThreshold, nextLobbyStart));
        Assert.True(planner.TryStart(true, null, DefaultElapsedThreshold, nextLobbyStart + 540_000));
    }

    [Theory]
    [InlineData(60)]
    [InlineData(null)]
    public void DisabledConfigLeavesResetUnattempted(int? remainingSeconds)
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);
        long now = LobbyStart + 540_000;

        Assert.False(planner.TryStart(false, remainingSeconds, DefaultElapsedThreshold, now));
        Assert.False(planner.PendingEndGame);
        Assert.True(planner.TryStart(true, remainingSeconds, DefaultElapsedThreshold, now));
    }

    [Fact]
    public void DisconnectCancelsPendingEndGameAndFallbackWaitsForNextLobby()
    {
        var planner = new LobbyTimerResetPlanner();
        planner.OnLobbyStart(LobbyStart);
        long nextLobbyStart = LobbyStart + 600_000;

        Assert.True(planner.TryStart(true, 60, DefaultElapsedThreshold, LobbyStart + 540_000));
        planner.OnDisconnected();

        Assert.False(planner.PendingEndGame);
        Assert.False(planner.CanAttempt);
        Assert.Equal(0, planner.ElapsedSeconds(nextLobbyStart));
        Assert.False(planner.TryStart(true, null, DefaultElapsedThreshold, nextLobbyStart));

        planner.OnLobbyStart(nextLobbyStart);
        Assert.False(planner.TryStart(true, null, DefaultElapsedThreshold, nextLobbyStart));
        Assert.True(planner.TryStart(true, null, DefaultElapsedThreshold, nextLobbyStart + 540_000));
    }
}
