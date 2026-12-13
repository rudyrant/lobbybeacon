using LobbyBeacon.Core;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class AutoChatThresholdTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, true)]
    [InlineData(6, true)]
    [InlineData(15, true)]
    public void DefaultThresholdCountsTheHost(int playerCount, bool expected)
    {
        Assert.Equal(expected, AutoChatPolicy.MeetsPlayerThreshold(playerCount, AutoChatPolicy.DefaultMinPlayers));
    }

    [Theory]
    [InlineData(2, 3, false)]
    [InlineData(3, 3, true)]
    [InlineData(5, 6, false)]
    [InlineData(6, 6, true)]
    [InlineData(0, 0, false)]
    [InlineData(1, 0, true)]
    [InlineData(0, -1, false)]
    [InlineData(1, -1, true)]
    public void ConfiguredThresholdIsClampedToOne(int playerCount, int minimum, bool expected)
    {
        Assert.Equal(expected, AutoChatPolicy.MeetsPlayerThreshold(playerCount, minimum));
    }

    [Fact]
    public void DroppingQueuedAutomatedChatPreservesManualPostsAndCooldown()
    {
        var limiter = new ChatRateLimiter(3.5);
        var now = DateTimeOffset.UnixEpoch;
        limiter.Enqueue("Previous message");
        Assert.True(limiter.TryDequeue(now, out _));

        limiter.Enqueue("Automatic greeting", isAutomated: true);
        limiter.Enqueue("Manual post");
        limiter.Enqueue("Automatic reminder", isAutomated: true);
        limiter.DropAutomatedMessages();

        Assert.Equal(1, limiter.PendingCount);
        Assert.False(limiter.TryDequeue(now.AddSeconds(1), out _));
        Assert.True(limiter.TryDequeue(now.AddSeconds(4.5), out string message));
        Assert.Equal("Manual post", message);
        Assert.Equal(0, limiter.PendingCount);
    }

    [Fact]
    public void ManualPostOfQueuedAutomatedTextSurvivesDroppingAutomatedChat()
    {
        var limiter = new ChatRateLimiter(3.5);
        limiter.Enqueue("Same announcement", isAutomated: true);
        limiter.Enqueue("Same announcement");
        limiter.Enqueue("Same announcement", isAutomated: true);

        limiter.DropAutomatedMessages();

        Assert.Equal(1, limiter.PendingCount);
        Assert.True(limiter.TryDequeue(DateTimeOffset.UnixEpoch, out string message));
        Assert.Equal("Same announcement", message);
    }
}
