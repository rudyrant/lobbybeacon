using LobbyBeacon.Core;
using Xunit;

namespace LobbyBeacon.Tests;

public sealed class RoomCodeAndSanitizerTests
{
    [Theory]
    [InlineData("ABCDEF", true)]
    [InlineData("ZZZAAA", true)]
    [InlineData("abcdef", false)]
    [InlineData("ABCDE", false)]
    [InlineData("ABCDEFG", false)]
    [InlineData("ABC123", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void RoomCodeValidator_MatchesStrictSixUppercaseLetters(string? input, bool expected)
    {
        Assert.Equal(expected, RoomCodeValidator.IsValid(input));
    }

    [Theory]
    [InlineData(" abcdef ", "ABCDEF")]
    [InlineData("XyZwPq", "XYZWPQ")]
    [InlineData("123456", null)]
    [InlineData("ABC", null)]
    public void RoomCodeValidator_Normalize_UppercasesOrRejects(string input, string? expected)
    {
        Assert.Equal(expected, RoomCodeValidator.Normalize(input));
    }

    [Fact]
    public void ChatSanitizer_StripsControlCharsAndTruncatesTo75()
    {
        string raw = "Hello\x00\x07\nWorld\t" + new string('A', 120);
        string cleaned = ChatSanitizer.SanitizeAndTruncate(raw);

        Assert.Equal(75, cleaned.Length);
        Assert.DoesNotContain('\n', cleaned);
        Assert.DoesNotContain('\t', cleaned);
        Assert.DoesNotContain('\0', cleaned);
        Assert.DoesNotContain('\x07', cleaned);
        Assert.StartsWith("Hello World ", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void ChatSanitizer_DoesNotSplitSurrogatePairs()
    {
        string prefix = new string('x', 74);
        string withEmoji = prefix + "\U0001F680";
        string cleaned = ChatSanitizer.SanitizeAndTruncate(withEmoji);
        Assert.Equal(prefix, cleaned);
    }
}

public sealed class ChatRateLimiterAndDebounceTests
{
    [Fact]
    public void RateLimiter_ClampsMinIntervalToAtLeast4Point5Seconds()
    {
        var limiter = new ChatRateLimiter(0.5);
        Assert.Equal(4.5, limiter.MinIntervalSeconds, 3);
    }

    [Fact]
    public void RateLimiter_DeduplicatesQueuedMessagesAndEnforcesCooldown()
    {
        var limiter = new ChatRateLimiter(5.0);
        Assert.True(limiter.Enqueue("First message"));
        Assert.False(limiter.Enqueue("First message"));
        Assert.True(limiter.Enqueue("Second message"));
        Assert.Equal(2, limiter.PendingCount);

        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        Assert.True(limiter.TryDequeue(t0, out string msg1));
        Assert.Equal("First message", msg1);

        Assert.False(limiter.TryDequeue(t0.AddSeconds(4.4), out _));
        Assert.False(limiter.TryDequeue(t0.AddSeconds(4.99), out _));
        Assert.True(limiter.TryDequeue(t0.AddSeconds(5.0), out string msg2));
        Assert.Equal("Second message", msg2);
        Assert.Equal(0, limiter.PendingCount);
    }

    [Fact]
    public void JoinBurstDebouncer_CoalescesRapidJoins()
    {
        var debouncer = new JoinBurstDebouncer(3.5);
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);

        debouncer.NotifyJoin(t0);
        debouncer.NotifyJoin(t0.AddSeconds(1.0));
        debouncer.NotifyJoin(t0.AddSeconds(2.0));

        Assert.True(debouncer.IsPending);
        Assert.Equal(3, debouncer.CoalescedJoins);
        Assert.False(debouncer.PollDue(t0.AddSeconds(5.4)));
        Assert.True(debouncer.PollDue(t0.AddSeconds(5.5)));
        Assert.False(debouncer.IsPending);
        Assert.False(debouncer.PollDue(t0.AddSeconds(10.0)));
    }

    [Fact]
    public void FreeChatGuard_BlocksWhenAccountDisallowsFreeChat()
    {
        var result = FreeChatGuard.Evaluate(
            accountFreeChatAllowed: false,
            settingsChatMode: FreeChatGuard.ModeFreeChatOrQuickChat,
            serverChatMode: FreeChatGuard.ModeFreeChatOrQuickChat);

        Assert.False(result.CanSendFreeChat);
        Assert.Contains("Account", result.ShortStatus);
        Assert.NotNull(result.BlockReason);
    }

    [Fact]
    public void FreeChatGuard_BlocksWhenSettingsOrServerIsQuickChatOnly()
    {
        var settingsBlocked = FreeChatGuard.Evaluate(
            accountFreeChatAllowed: true,
            settingsChatMode: FreeChatGuard.ModeQuickChatOnly,
            serverChatMode: 0);
        Assert.False(settingsBlocked.CanSendFreeChat);
        Assert.Contains("Quick Chat Only", settingsBlocked.BlockReason);

        var serverBlocked = FreeChatGuard.Evaluate(
            accountFreeChatAllowed: true,
            settingsChatMode: FreeChatGuard.ModeFreeChatOrQuickChat,
            serverChatMode: FreeChatGuard.ModeQuickChatOnly);
        Assert.False(serverBlocked.CanSendFreeChat);
        Assert.Contains("Quick-Chat-Only", serverBlocked.BlockReason);
    }

    [Fact]
    public void FreeChatGuard_AllowsWhenFreeChatEnabledOrUnknown()
    {
        var allowed = FreeChatGuard.Evaluate(
            accountFreeChatAllowed: true,
            settingsChatMode: FreeChatGuard.ModeFreeChatOrQuickChat,
            serverChatMode: FreeChatGuard.ModeFreeChatOrQuickChat);
        Assert.True(allowed.CanSendFreeChat);
        Assert.Equal("Free (Srv:1)", allowed.ShortStatus);
        Assert.Null(allowed.BlockReason);

        var unknown = FreeChatGuard.Evaluate(null, null, 0);
        Assert.True(unknown.CanSendFreeChat);
        Assert.Equal("Unknown (Srv:-)", unknown.ShortStatus);
    }
}

public sealed class TemplateAndStateTests
{
    [Fact]
    public void BeaconStateJson_RoundTripsAndNormalizes()
    {
        var state = new BeaconState
        {
            RoomCode = "ABCDEF",
            Region = "North America",
            Status = BeaconStatus.InLobby,
            Players = 6,
            MaxPlayers = 15,
            Map = "Polus",
            ModName = "EHR",
            UpdatedUtc = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero),
            Seq = 12
        };

        string json = BeaconStateJson.Serialize(state);
        Assert.True(BeaconStateJson.TryDeserialize(json, out var decoded));
        Assert.NotNull(decoded);
        Assert.Equal(state.RoomCode, decoded!.RoomCode);
        Assert.Equal(state.Region, decoded.Region);
        Assert.Equal(state.Status, decoded.Status);
        Assert.Equal(state.Players, decoded.Players);
        Assert.Equal(state.MaxPlayers, decoded.MaxPlayers);
        Assert.Equal(state.Map, decoded.Map);
        Assert.Equal(state.ModName, decoded.ModName);
        Assert.Equal(state.Seq, decoded.Seq);
    }

    [Fact]
    public void BeaconState_StalenessDetection_TransitionsToClosedUnlessManualOverride()
    {
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        var state = new BeaconState
        {
            RoomCode = "ABCDEF",
            Status = BeaconStatus.InLobby,
            UpdatedUtc = t0
        };

        Assert.False(state.IsStale(t0.AddSeconds(120), 120));
        Assert.Equal(BeaconStatus.InLobby, state.GetEffectiveStatus(t0.AddSeconds(120), 120));

        Assert.True(state.IsStale(t0.AddSeconds(121), 120));
        Assert.Equal(BeaconStatus.Closed, state.GetEffectiveStatus(t0.AddSeconds(121), 120, isManualOverride: false));
        Assert.Equal(BeaconStatus.InLobby, state.GetEffectiveStatus(t0.AddSeconds(121), 120, isManualOverride: true));
    }

    [Theory]
    [InlineData(BeaconStatus.InLobby, "NOT STARTING! Leave & join MOD code: ABCDEF (14/15)")]
    [InlineData(BeaconStatus.InGame, "Mod game active! Leave & join code: ABCDEF (14/15)")]
    [InlineData(BeaconStatus.Closed, "Setting up next EHR lobby! New code soon!")]
    public void TemplateFormatter_FormatsDefaultAnnouncements(string status, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        var state = new BeaconState
        {
            RoomCode = "ABCDEF",
            Region = "VeryLongCustomRegionNameThatPushesMessageOverLimit",
            Status = status,
            Players = 14,
            MaxPlayers = 15,
            Map = "Polus",
            ModName = "EHR",
            UpdatedUtc = now
        };

        string msg = TemplateFormatter.FormatAnnouncement(
            state,
            now,
            120,
            false,
            TemplateFormatter.DefaultTemplateOpen,
            TemplateFormatter.DefaultTemplateInGame,
            TemplateFormatter.DefaultTemplateClosed);

        Assert.Equal(expected, msg);
        Assert.True(msg.Length < 65);
    }

    [Fact]
    public void TemplateFormatter_TruncatesAn85CharacterAnnouncementTo75()
    {
        var now = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        var state = new BeaconState
        {
            RoomCode = "ABCDEF",
            Status = BeaconStatus.InLobby,
            UpdatedUtc = now
        };

        string msg = TemplateFormatter.FormatAnnouncement(
            state, now, 120, false, "{code} " + new string('x', 78), "", "");

        Assert.Equal("ABCDEF " + new string('x', 68), msg);
    }
}

public sealed class CommandParserAndPlannerTests
{
    [Theory]
    [InlineData("/bcode abcdef", BeaconCommandKind.SetCode, "ABCDEF")]
    [InlineData("/bauto", BeaconCommandKind.SetAuto, null)]
    [InlineData("/bstatus open", BeaconCommandKind.SetStatus, "InLobby")]
    [InlineData("/bstatus ingame", BeaconCommandKind.SetStatus, "InGame")]
    [InlineData("/bstatus closed", BeaconCommandKind.SetStatus, "Closed")]
    [InlineData("/bpause", BeaconCommandKind.Pause, null)]
    [InlineData("/bresume", BeaconCommandKind.Resume, null)]
    [InlineData("/bpost", BeaconCommandKind.SendNow, null)]
    [InlineData("/bnow", BeaconCommandKind.SendNow, null)]
    [InlineData("/binfo", BeaconCommandKind.Info, null)]
    [InlineData("/bhud", BeaconCommandKind.ToggleHud, null)]
    public void CommandParser_ParsesValidCommands(string input, BeaconCommandKind expectedKind, string? expectedArg)
    {
        Assert.True(CommandParser.IsBeaconCommand(input));
        var parsed = CommandParser.Parse(input);
        Assert.Equal(expectedKind, parsed.Kind);
        Assert.Equal(expectedArg, parsed.Argument);
    }

    [Theory]
    [InlineData("/bcode 123")]
    [InlineData("/bstatus invalid")]
    public void CommandParser_RejectsInvalidArguments(string input)
    {
        Assert.True(CommandParser.IsBeaconCommand(input));
        var parsed = CommandParser.Parse(input);
        Assert.Equal(BeaconCommandKind.Invalid, parsed.Kind);
        Assert.NotNull(parsed.Error);
    }

    [Fact]
    public void SlotRotationPlanner_KicksOldestAfterGraceWhenNearFull()
    {
        var planner = new SlotRotationPlanner();
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        planner.RecordJoin(101, t0);
        planner.RecordJoin(102, t0.AddSeconds(10));

        // Not near full -> null
        Assert.Null(planner.SelectRotationTarget(5, 15, 45, t0.AddSeconds(60)));
        // Near full, before grace -> null
        Assert.Null(planner.SelectRotationTarget(14, 15, 45, t0.AddSeconds(40)));
        // Near full, after grace -> oldest (101)
        Assert.Equal(101, planner.SelectRotationTarget(14, 15, 45, t0.AddSeconds(50)));
    }

    [Theory]
    [InlineData(10, 9, 15, false)]
    [InlineData(10, 10, 15, true)]
    [InlineData(1, 1, 15, false)]
    [InlineData(1, 2, 15, true)]
    [InlineData(99, 13, 15, false)]
    [InlineData(99, 14, 15, true)]
    [InlineData(10, 2, 2, true)]
    public void RotationClampsCustomPlayerThreshold(int threshold, int players, int capacity, bool shouldRotate)
    {
        var planner = new SlotRotationPlanner();
        var now = DateTimeOffset.UnixEpoch;
        planner.RecordJoin(101, now);
        planner.RecordJoin(102, now.AddSeconds(10));

        Assert.Null(planner.SelectRotationTarget(players, capacity, 45, now.AddSeconds(44), rotateMinPlayers: threshold));
        int? target = planner.SelectRotationTarget(players, capacity, 45, now.AddSeconds(60), rotateMinPlayers: threshold);
        Assert.Equal(shouldRotate ? 101 : (int?)null, target);
    }

    [Fact]
    public void IntentionalRehostWaitsForExitAndSettlesEvenWithAutoRehostDisabled()
    {
        var planner = new LobbyHostingPlanner();
        var now = DateTimeOffset.UnixEpoch;
        planner.OnLobbyHosted();
        Assert.True(planner.RequestIntentionalRehost(now));
        Assert.False(planner.RequestIntentionalRehost(now, waitForDisconnect: true));
        Assert.Null(planner.PollDue(now, startupReady: true, rehostReady: true));

        var disconnectedAt = now.AddSeconds(1);
        planner.OnDisconnected(disconnectedAt, reason: 0, wasHosting: true, autoRehostEnabled: false);
        planner.CancelDisabledAttempts(autoHostEnabled: false, autoRehostEnabled: false);
        Assert.False(planner.RequestIntentionalRehost(disconnectedAt, waitForDisconnect: false));
        Assert.Equal(disconnectedAt.AddSeconds(1.5), planner.NextAttemptUtc);
        Assert.Null(planner.PollDue(disconnectedAt.AddSeconds(1.499), startupReady: false, rehostReady: true));
        Assert.Equal(LobbyHostAttempt.Rehost, planner.PollDue(disconnectedAt.AddSeconds(1.5), startupReady: false, rehostReady: true));

        planner.OnLobbyHosted();
        planner.OnDisconnected(now.AddSeconds(5), reason: 0, wasHosting: true, autoRehostEnabled: true);
        Assert.False(planner.IsIntentionalRehost);
        Assert.Null(planner.PollDue(now.AddMinutes(1), startupReady: true, rehostReady: true));
    }

    [Fact]
    public void IntentionalRehostWhenDisconnectedIsImmediatelyDueAndCanRetry()
    {
        var planner = new LobbyHostingPlanner();
        var now = DateTimeOffset.UnixEpoch;
        planner.RequestIntentionalRehost(now);
        planner.CancelDisabledAttempts(autoHostEnabled: false, autoRehostEnabled: false);
        Assert.Equal(now, planner.NextAttemptUtc);
        Assert.Null(planner.PollDue(now, startupReady: false, rehostReady: false));
        Assert.Equal(LobbyHostAttempt.Rehost, planner.PollDue(now, startupReady: false, rehostReady: true));

        planner.OnDisconnected(now.AddSeconds(1), reason: 215, wasHosting: false, autoRehostEnabled: false);
        Assert.NotNull(planner.NextAttemptUtc);
        planner.OnDisconnected(now.AddSeconds(2), reason: 10, wasHosting: false, autoRehostEnabled: false);
        Assert.False(planner.IsIntentionalRehost);
        Assert.Null(planner.NextAttemptUtc);
    }

    [Fact]
    public void StartupAutoHost_RequiresSixContinuousSecondsOfReadiness()
    {
        var planner = new LobbyHostingPlanner();
        var now = DateTimeOffset.UnixEpoch;

        Assert.Null(planner.PollDue(now, startupReady: false, rehostReady: true));
        Assert.Null(planner.PollDue(now.AddSeconds(10), startupReady: true, rehostReady: true));
        Assert.Null(planner.PollDue(now.AddSeconds(15), startupReady: false, rehostReady: true));
        Assert.Null(planner.PollDue(now.AddSeconds(20), startupReady: true, rehostReady: true));
        Assert.Null(planner.PollDue(now.AddSeconds(25.999), startupReady: true, rehostReady: true));
        Assert.Equal(LobbyHostAttempt.Startup, planner.PollDue(now.AddSeconds(26), startupReady: true, rehostReady: true));
        Assert.Null(planner.PollDue(now.AddSeconds(27), startupReady: true, rehostReady: true));

        planner.OnLobbyHosted();
        planner.OnDisconnected(now.AddSeconds(28), reason: 104, wasHosting: true, autoRehostEnabled: false);
        Assert.False(planner.StartupPending);
        Assert.Null(planner.PollDue(now.AddMinutes(2), startupReady: true, rehostReady: true));
    }

    [Fact]
    public void StartupAutoHost_RetriesAtTenTwentyThirtyThenSixtySeconds()
    {
        var planner = new LobbyHostingPlanner();
        var now = DateTimeOffset.UnixEpoch;
        planner.PollDue(now, startupReady: true, rehostReady: true);
        now = now.AddSeconds(6);
        Assert.Equal(LobbyHostAttempt.Startup, planner.PollDue(now, startupReady: true, rehostReady: true));
        Assert.False(planner.IsAttemptTimedOut(now.AddSeconds(19.999)));
        now = now.AddSeconds(20);
        Assert.True(planner.IsAttemptTimedOut(now));

        foreach (int delaySeconds in new[] { 10, 20, 30, 60, 60, 60 })
        {
            planner.ScheduleRetry(now);
            var due = now.AddSeconds(delaySeconds);
            Assert.Equal(due, planner.NextAttemptUtc);
            Assert.Null(planner.PollDue(due.AddMilliseconds(-1), startupReady: true, rehostReady: true));
            Assert.Equal(LobbyHostAttempt.Startup, planner.PollDue(due, startupReady: true, rehostReady: true));
            now = due.AddSeconds(1);
        }
    }

    [Fact]
    public void AutoRehost_KeepsRetryingAfterFiveTransientFailures()
    {
        var planner = new LobbyHostingPlanner(new Random(42));
        var now = DateTimeOffset.UnixEpoch;
        planner.OnLobbyHosted();

        for (int attempt = 0; attempt < 9; attempt++)
        {
            planner.OnDisconnected(now, reason: 104, wasHosting: attempt == 0, autoRehostEnabled: true);
            var due = Assert.IsType<DateTimeOffset>(planner.NextAttemptUtc);
            if (attempt < 5)
                Assert.InRange((due - now).TotalSeconds, 5, 10);
            else
                Assert.Equal(now.AddSeconds(60), due);

            planner.OnDisconnected(now.AddSeconds(1), reason: 215, wasHosting: false, autoRehostEnabled: true);
            Assert.Equal(due, planner.NextAttemptUtc);
            Assert.Null(planner.PollDue(due.AddMilliseconds(-1), startupReady: true, rehostReady: true));
            Assert.Null(planner.PollDue(due, startupReady: true, rehostReady: false));
            Assert.Equal(LobbyHostAttempt.Rehost, planner.PollDue(due, startupReady: true, rehostReady: true));
            now = due.AddSeconds(1);
        }
    }

    [Theory]
    [InlineData(6)]   // Banned
    [InlineData(11)]  // NotAuthorized
    [InlineData(115)] // DuplicateConnectionDetected
    public void AutomaticHosting_StopsOnTerminalDisconnectEvenBetweenAttempts(int reason)
    {
        var now = DateTimeOffset.UnixEpoch;
        var startup = new LobbyHostingPlanner();
        startup.PollDue(now, startupReady: true, rehostReady: true);
        Assert.Equal(LobbyHostAttempt.Startup, startup.PollDue(now.AddSeconds(6), startupReady: true, rehostReady: true));
        startup.OnDisconnected(now.AddSeconds(7), reason: 215, wasHosting: false, autoRehostEnabled: false);
        Assert.Equal(now.AddSeconds(17), startup.NextAttemptUtc);
        startup.OnDisconnected(now.AddSeconds(8), reason, wasHosting: false, autoRehostEnabled: false);
        Assert.False(startup.StartupPending);
        Assert.Null(startup.NextAttemptUtc);
        Assert.Null(startup.PollDue(now.AddMinutes(2), startupReady: true, rehostReady: true));

        var rehost = new LobbyHostingPlanner();
        rehost.OnLobbyHosted();
        rehost.OnDisconnected(now, reason: 104, wasHosting: true, autoRehostEnabled: true);
        Assert.NotNull(rehost.NextAttemptUtc);
        rehost.OnDisconnected(now.AddSeconds(1), reason, wasHosting: false, autoRehostEnabled: true);
        Assert.Null(rehost.NextAttemptUtc);
        Assert.Null(rehost.PollDue(now.AddMinutes(2), startupReady: true, rehostReady: true));
    }

    [Fact]
    public void StartupAutoHost_StopsOnTerminalDisconnectBeforeFirstAttempt()
    {
        var now = DateTimeOffset.UnixEpoch;
        var planner = new LobbyHostingPlanner();
        planner.OnDisconnected(now, reason: 11, wasHosting: false, autoRehostEnabled: false);
        Assert.Null(planner.PollDue(now, startupReady: true, rehostReady: true));
        Assert.Null(planner.PollDue(now.AddSeconds(6), startupReady: true, rehostReady: true));
    }

    [Theory]
    [InlineData(0, false)]   // ExitGame
    [InlineData(208, false)] // IntentionalLeaving
    [InlineData(16, false)]  // Destroy
    [InlineData(6, false)]   // Banned
    [InlineData(10, false)]  // Hacking
    [InlineData(115, false)] // DuplicateConnectionDetected
    [InlineData(104, true)]  // LobbyInactivity
    [InlineData(105, true)]  // MatchmakerInactivity
    [InlineData(116, true)]  // TooManyRequests
    [InlineData(215, true)]  // ClientTimeout
    [InlineData(17, true)]   // Error
    [InlineData(255, true)]  // Unknown
    public void RehostPolicy_FiltersVoluntaryAndFatalDisconnects(int reasonCode, bool expected)
    {
        Assert.Equal(expected, RehostPolicy.ShouldAutoRehost(reasonCode));
    }

    [Fact]
    public void BeaconState_ShouldAcceptIncoming_RejectsStaleFileOverNewerHttpAndHandlesRestart()
    {
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        var newer = new BeaconState { RoomCode = "NEWCOD", Status = BeaconStatus.InLobby, UpdatedUtc = t0.AddSeconds(10), Seq = 5 };
        var staleFile = new BeaconState { RoomCode = "OLDCOD", Status = BeaconStatus.InLobby, UpdatedUtc = t0, Seq = 99 };
        var restartedPublisher = new BeaconState { RoomCode = "RSTCOD", Status = BeaconStatus.InLobby, UpdatedUtc = t0.AddSeconds(12), Seq = 1 };
        var sameTimeHigherSeq = new BeaconState { RoomCode = "SEQCOD", Status = BeaconStatus.InGame, UpdatedUtc = t0.AddSeconds(10), Seq = 6 };
        var sameTimeSameSeq = new BeaconState { RoomCode = "DUPCOD", Status = BeaconStatus.InGame, UpdatedUtc = t0.AddSeconds(10), Seq = 5 };

        Assert.True(BeaconState.ShouldAcceptIncoming(null, staleFile));
        Assert.False(BeaconState.ShouldAcceptIncoming(newer, staleFile));
        Assert.True(BeaconState.ShouldAcceptIncoming(newer, restartedPublisher));
        Assert.True(BeaconState.ShouldAcceptIncoming(newer, sameTimeHigherSeq));
        Assert.False(BeaconState.ShouldAcceptIncoming(newer, sameTimeSameSeq));
    }

    [Fact]
    public void SlotRotationPlanner_PruneMissingRemovesStaleClients()
    {
        var planner = new SlotRotationPlanner();
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        planner.RecordJoin(101, t0);
        planner.RecordJoin(102, t0.AddSeconds(5));

        planner.PruneMissing(id => id == 102);
        Assert.Equal(1, planner.TrackedCount);
        Assert.Equal(102, planner.SelectRotationTarget(14, 15, 45, t0.AddSeconds(60)));
    }

    [Fact]
    public void ChatSchedulers_AllowRuntimeIntervalUpdatesWithClamping()
    {
        var limiter = new ChatRateLimiter(5.0);
        limiter.UpdateMinInterval(1.0);
        Assert.Equal(4.5, limiter.MinIntervalSeconds, 3);
        limiter.UpdateMinInterval(5.5);
        Assert.Equal(5.5, limiter.MinIntervalSeconds, 3);

        var debouncer = new JoinBurstDebouncer(3.5);
        debouncer.UpdateDelay(0.1);
        Assert.Equal(0.5, debouncer.DelaySeconds, 3);
        debouncer.UpdateDelay(6.0);
        Assert.Equal(6.0, debouncer.DelaySeconds, 3);
    }

    [Fact]
    public void RegionHelper_DetectsMismatchAndMatchesAliases()
    {
        Assert.False(RegionHelper.IsMismatch("North America", "NA"));
        Assert.True(RegionHelper.IsMismatch("Europe", "North America"));
        Assert.False(RegionHelper.IsMismatch("", "North America"));
    }

    [Theory]
    [InlineData("North America", "north america", true)]
    [InlineData("Official North America (East)", " AmErIcA ", true)]
    [InlineData("Europe", "North America", false)]
    [InlineData("Asia", " ", false)]
    [InlineData("Asia", null, false)]
    [InlineData(null, "North America", false)]
    public void RegionHelper_MatchesPreferenceByCaseInsensitiveSubstring(string? regionName, string? preference, bool expected)
    {
        Assert.Equal(expected, RegionHelper.MatchesPreference(regionName, preference));
    }
}
