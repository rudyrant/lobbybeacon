using LobbyBeacon.Core;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class SpamModerationPolicyTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private readonly SpamModerationPolicy _policy = new();

    [Theory]
    [InlineData("staaaart")]
    [InlineData("gooooo")]
    [InlineData("  PRESS, START!")]
    [InlineData("strt")]
    [InlineData("stat")]
    [InlineData("stert")]
    [InlineData("begin")]
    [InlineData("hurry")]
    [InlineData("faster")]
    [InlineData("start please....................")]
    public void StartSpamProducesAReactiveRedirect(string message)
    {
        Assert.Equal(ModerationAction.ReactiveBump, Evaluate(message).Action);
        Assert.Equal(0, _policy.KickedCount);
    }

    [Theory]
    [InlineData("stuuupid")]
    [InlineData("duuumb")]
    [InlineData("dumbass")]
    [InlineData("ASSHOLE")]
    [InlineData("shut,   up")]
    [InlineData("hey host, I have been waiting a long time and this sucks")]
    [InlineData("how do i join, you idiot")]
    public void AbuseKicksImmediatelyEvenInLongOrRedirectMessages(string message)
    {
        var decision = Evaluate(message);
        Assert.Equal(ModerationAction.Kick, decision.Action);
        Assert.False(decision.ShouldBumpCode);
        Assert.NotEmpty(decision.Reason);
        Assert.Equal(1, _policy.KickedCount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("how do i join the mod")]
    [InlineData("start code")]
    [InlineData("start join")]
    [InlineData("how to start")]
    [InlineData("start mod")]
    [InlineData("when can you start this round please")]
    [InlineData("restart the game")]
    [InlineData("good morning")]
    [InlineData("dumbbell")]
    [InlineData("shut down")]
    [InlineData("scunthorpe")]
    public void OrdinaryChatDoesNotCountAsSpamOrAbuse(string? message)
    {
        Assert.Equal(ModerationAction.None, Evaluate(message).Action);
        Assert.Equal(0, _policy.KickedCount);
        Assert.Equal(ModerationAction.ReactiveBump, Evaluate("start").Action);
    }

    [Fact]
    public void StrikesArePerClientAndCooldownIsShared()
    {
        Assert.True(Evaluate("start").ShouldBumpCode);
        Assert.Equal(ModerationAction.None, Evaluate("go", clientId: 2, identity: "other-player", seconds: 1).Action);
        var kick = Evaluate("start", seconds: 2);
        Assert.Equal(ModerationAction.Kick, kick.Action);
        Assert.False(kick.ShouldBumpCode);
        var secondKick = Evaluate("start", clientId: 2, identity: "other-player", seconds: 12);
        Assert.Equal(ModerationAction.Kick, secondKick.Action);
        Assert.True(secondKick.ShouldBumpCode);
        Assert.Equal(2, _policy.KickedCount);
    }

    [Fact]
    public void LeavingClearsStrikesButKickedIdentitySurvivesUntilNextLobby()
    {
        Assert.Equal(ModerationAction.ReactiveBump, Evaluate("start").Action);
        _policy.ClearClient(1);
        Assert.Equal(ModerationAction.ReactiveBump, Evaluate("start", seconds: 12).Action);
        Assert.Equal(ModerationAction.Kick, Evaluate("start", seconds: 13).Action);
        _policy.ClearClient(1);
        Assert.Equal(ModerationAction.None, Evaluate("hello", clientId: 7, identity: "  PLAYER ").Action);
        Assert.Equal(ModerationAction.Ban, Evaluate("stert", clientId: 7, identity: "  PLAYER ").Action);
        Assert.Equal(2, _policy.KickedCount);

        _policy.ResetForNewLobby();
        Assert.Equal(ModerationAction.ReactiveBump, Evaluate("start", clientId: 7).Action);
        Assert.Equal(2, _policy.KickedCount);
    }

    [Fact]
    public void ImmediateInsultKickAndRejoinBanCanBeDisabledIndependently()
    {
        Assert.Equal(ModerationAction.None, Evaluate("stupid", kickInsults: false).Action);
        Assert.Equal(ModerationAction.Kick, Evaluate("stupid").Action);
        Assert.Equal(ModerationAction.ReactiveBump, Evaluate("start", clientId: 2, banOnRejoin: false).Action);
        Assert.Equal(ModerationAction.Ban, Evaluate("stupid", clientId: 2, kickInsults: false).Action);
    }

    [Fact]
    public void ThresholdClampsToOneAndBlankIdentitiesDoNotMatchEachOther()
    {
        Assert.Equal(ModerationAction.Kick, Evaluate("start", identity: " ", kickStrikes: 0).Action);
        Assert.Equal(ModerationAction.Kick, Evaluate("dumb", clientId: 2, identity: null).Action);
    }

    private ModerationDecision Evaluate(
        string? message,
        int clientId = 1,
        string? identity = "player",
        int seconds = 0,
        int kickStrikes = 2,
        bool kickInsults = true,
        bool banOnRejoin = true) =>
        _policy.Evaluate(clientId, identity, message, Now.AddSeconds(seconds), kickStrikes, kickInsults, banOnRejoin, 12);
}
