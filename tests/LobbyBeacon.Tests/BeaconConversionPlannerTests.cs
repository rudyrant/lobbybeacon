using LobbyBeacon.Core;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class BeaconConversionPlannerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 13, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ColdStaging_StaysSilentUntilBatchTrigger_ThenLatchesBatchDropAndFlushes()
    {
        var planner = new BeaconConversionPlanner();

        // Filling from 5 -> 11 stays silent in ColdStaging (no chat, no rotation, no start-spam kick).
        var d1 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 1, beaconPlayers: 7, T0,
            batchDropEnabled: true, coldHostMaxPlayers: 3, warmHostPausePlayers: 13,
            batchTriggerPlayers: 12, batchEarlyTriggerPlayers: 8, batchEarlyHoldSeconds: 45,
            batchDropDurationSeconds: 45, warmMinPlayersForChat: 5, configuredReminderSeconds: 35);
        Assert.Equal(BeaconConversionPhase.ColdStaging, d1.Phase);
        Assert.False(d1.AllowAutomatedChat);
        Assert.False(d1.AllowSlotRotation);
        Assert.False(d1.AllowStartSpamKick);
        Assert.True(d1.HideTargetPlayerCount);

        // Hitting 12 triggers BatchDrop immediately.
        var d2 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 1, beaconPlayers: 12, T0.AddSeconds(10),
            batchDropEnabled: true, coldHostMaxPlayers: 3, warmHostPausePlayers: 13,
            batchTriggerPlayers: 12, batchEarlyTriggerPlayers: 8, batchEarlyHoldSeconds: 45,
            batchDropDurationSeconds: 45, warmMinPlayersForChat: 5, configuredReminderSeconds: 35);
        Assert.Equal(BeaconConversionPhase.BatchDrop, d2.Phase);
        Assert.True(d2.ShouldTriggerBatchAnnouncement);
        Assert.True(d2.AllowAutomatedChat);
        Assert.True(d2.UseBatchDropTemplate);
        Assert.True(d2.HideTargetPlayerCount);
        Assert.False(d2.AllowSlotRotation);
        Assert.Equal(15.0, d2.EffectiveReminderSeconds, 1);

        // As players drain from 12 -> 4, BatchDrop stays latched so stragglers still see the code.
        var d3 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 2, beaconPlayers: 4, T0.AddSeconds(20),
            batchDropEnabled: true, coldHostMaxPlayers: 3, warmHostPausePlayers: 13,
            batchTriggerPlayers: 12, batchEarlyTriggerPlayers: 8, batchEarlyHoldSeconds: 45,
            batchDropDurationSeconds: 45, warmMinPlayersForChat: 5, configuredReminderSeconds: 35);
        Assert.Equal(BeaconConversionPhase.BatchDrop, d3.Phase);
        Assert.False(d3.ShouldTriggerBatchAnnouncement);
        Assert.True(d3.AllowAutomatedChat);
        Assert.False(d3.ShouldFlushRehost);

        // Once drained to <=2 after >=15s, cleanly requests a flush rehost.
        var d4 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 2, beaconPlayers: 2, T0.AddSeconds(26),
            batchDropEnabled: true, coldHostMaxPlayers: 3, warmHostPausePlayers: 13,
            batchTriggerPlayers: 12, batchEarlyTriggerPlayers: 8, batchEarlyHoldSeconds: 45,
            batchDropDurationSeconds: 45, warmMinPlayersForChat: 5, configuredReminderSeconds: 35);
        Assert.True(d4.ShouldFlushRehost);
        Assert.False(d4.AllowAutomatedChat);
    }

    [Fact]
    public void ColdStaging_EarlySafetyValveFiresAfterHoldingAt8Players()
    {
        var planner = new BeaconConversionPlanner();

        var d1 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 1, beaconPlayers: 8, T0,
            true, 3, 13, 12, 8, 45, 45, 5, 35);
        Assert.Equal(BeaconConversionPhase.ColdStaging, d1.Phase);

        var d2 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 1, beaconPlayers: 9, T0.AddSeconds(44),
            true, 3, 13, 12, 8, 45, 45, 5, 35);
        Assert.Equal(BeaconConversionPhase.ColdStaging, d2.Phase);

        var d3 = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 1, beaconPlayers: 8, T0.AddSeconds(45),
            true, 3, 13, 12, 8, 45, 45, 5, 35);
        Assert.Equal(BeaconConversionPhase.BatchDrop, d3.Phase);
        Assert.True(d3.ShouldTriggerBatchAnnouncement);
    }

    [Fact]
    public void WarmHost_TransitionsToWarmRefill_AndPausesWhenHostNearlyFull()
    {
        var planner = new BeaconConversionPlanner();

        var warm = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 6, beaconPlayers: 5, T0,
            true, 3, 13, 12, 8, 45, 45, 5, 35);
        Assert.Equal(BeaconConversionPhase.WarmRefill, warm.Phase);
        Assert.True(warm.AllowAutomatedChat);
        Assert.True(warm.AllowSlotRotation);
        Assert.False(warm.HideTargetPlayerCount);
        Assert.False(warm.UseBatchDropTemplate);

        var full = planner.Evaluate(BeaconStatus.InLobby, true, targetPlayers: 13, beaconPlayers: 10, T0.AddSeconds(5),
            true, 3, 13, 12, 8, 45, 45, 5, 35);
        Assert.Equal(BeaconConversionPhase.HostFullPaused, full.Phase);
        Assert.False(full.AllowAutomatedChat);
        Assert.False(full.AllowSlotRotation);
    }

    [Fact]
    public void AdaptiveMapPolicy_SwitchesToSkeldWhenCold_AndBackToPolusWithHysteresis()
    {
        // Cold (<=3) -> Skeld
        Assert.Equal("Skeld", AdaptiveMapPolicy.SelectDesiredMap(true, "Polus", "Skeld", BeaconStatus.InLobby, true, 1, 3, 6, "Polus"));
        Assert.Equal("Skeld", AdaptiveMapPolicy.SelectDesiredMap(true, "Polus", "Skeld", BeaconStatus.InLobby, true, 3, 3, 6, "Polus"));

        // Hysteresis band (4..5) keeps current map
        Assert.Equal("Skeld", AdaptiveMapPolicy.SelectDesiredMap(true, "Polus", "Skeld", BeaconStatus.InLobby, true, 4, 3, 6, "Skeld"));
        Assert.Equal("Polus", AdaptiveMapPolicy.SelectDesiredMap(true, "Polus", "Skeld", BeaconStatus.InLobby, true, 5, 3, 6, "Polus"));

        // Warm (>=6) -> Polus
        Assert.Equal("Polus", AdaptiveMapPolicy.SelectDesiredMap(true, "Polus", "Skeld", BeaconStatus.InLobby, true, 6, 3, 6, "Skeld"));

        // Disabled -> always PreferredMap
        Assert.Equal("Polus", AdaptiveMapPolicy.SelectDesiredMap(false, "Polus", "Skeld", BeaconStatus.InLobby, true, 1, 3, 6, "Skeld"));
    }

    [Fact]
    public void TemplateFormatter_HidesColdPlayerCount_AndUsesBatchDropTemplate()
    {
        var state = new BeaconState
        {
            RoomCode = "KONZAF",
            Status = BeaconStatus.InLobby,
            Players = 1,
            MaxPlayers = 15,
            UpdatedUtc = T0
        };

        string cold = TemplateFormatter.FormatAnnouncement(
            state, T0, 120, false,
            TemplateFormatter.DefaultTemplateOpen,
            TemplateFormatter.DefaultTemplateInGame,
            TemplateFormatter.DefaultTemplateClosed,
            hidePlayerCount: true,
            useBatchDropTemplate: false);
        Assert.Equal("NOT STARTING! Leave & join MOD code: KONZAF", cold);
        Assert.DoesNotContain("1/15", cold);

        string batch = TemplateFormatter.FormatAnnouncement(
            state, T0, 120, false,
            TemplateFormatter.DefaultTemplateOpen,
            TemplateFormatter.DefaultTemplateInGame,
            TemplateFormatter.DefaultTemplateClosed,
            hidePlayerCount: true,
            useBatchDropTemplate: true);
        Assert.Equal("MOVING NOW! Leave & join MOD code: KONZAF", batch);
        Assert.True(batch.Length <= ChatSanitizer.MaxAmongUsChatLength);
    }

    [Fact]
    public void SpamModeration_SkipsStartSpamDuringColdStaging_ButStillKicksInsults()
    {
        var policy = new SpamModerationPolicy();

        var startDuringCold = policy.Evaluate(10, "puid:a", "start", T0, 2, true, true, 12, moderateStartSpam: false);
        Assert.Equal(ModerationAction.None, startDuringCold.Action);
        Assert.False(startDuringCold.ShouldBumpCode);

        var insultDuringCold = policy.Evaluate(11, "puid:b", "stupid host", T0, 2, true, true, 12, moderateStartSpam: false);
        Assert.Equal(ModerationAction.Kick, insultDuringCold.Action);
    }

    [Fact]
    public void HostingPlanner_MarksAuthSuspectedExpiredAfterTwoConsecutiveTimeouts()
    {
        var planner = new LobbyHostingPlanner(new Random(1));
        Assert.False(planner.IsAuthSuspectedExpired);

        Assert.Null(planner.PollDue(T0, startupReady: true, rehostReady: false));
        Assert.Equal(LobbyHostAttempt.Startup, planner.PollDue(T0.AddSeconds(6), startupReady: true, rehostReady: false));
        planner.ScheduleRetry(T0.AddSeconds(26), isTimeout: true);
        Assert.Equal(1, planner.ConsecutiveTimeouts);
        Assert.False(planner.IsAuthSuspectedExpired);

        Assert.Equal(LobbyHostAttempt.Startup, planner.PollDue(T0.AddSeconds(37), startupReady: true, rehostReady: false));
        planner.ScheduleRetry(T0.AddSeconds(57), isTimeout: true);
        Assert.Equal(2, planner.ConsecutiveTimeouts);
        Assert.True(planner.IsAuthSuspectedExpired);

        planner.OnLobbyHosted();
        Assert.Equal(0, planner.ConsecutiveTimeouts);
        Assert.False(planner.IsAuthSuspectedExpired);
    }
}
