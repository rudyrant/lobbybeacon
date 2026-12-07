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
    public void ChatSanitizer_StripsControlCharsAndTruncatesTo100()
    {
        string raw = "Hello\x00\x07\nWorld\t" + new string('A', 120);
        string cleaned = ChatSanitizer.SanitizeAndTruncate(raw);

        Assert.True(cleaned.Length <= 100);
        Assert.DoesNotContain('\n', cleaned);
        Assert.DoesNotContain('\t', cleaned);
        Assert.DoesNotContain('\0', cleaned);
        Assert.DoesNotContain('\x07', cleaned);
        Assert.StartsWith("Hello World ", cleaned, StringComparison.Ordinal);
    }

    [Fact]
    public void ChatSanitizer_DoesNotSplitSurrogatePairs()
    {
        string prefix = new string('x', 99);
        string withEmoji = prefix + "\U0001F680";
        string cleaned = ChatSanitizer.SanitizeAndTruncate(withEmoji, 100);
        Assert.Equal(99, cleaned.Length);
        Assert.False(char.IsHighSurrogate(cleaned[^1]));
    }
}

public sealed class ChatRateLimiterAndDebounceTests
{
    [Fact]
    public void RateLimiter_ClampsMinIntervalToAtLeast3Point2Seconds()
    {
        var limiter = new ChatRateLimiter(0.5);
        Assert.Equal(3.2, limiter.MinIntervalSeconds, 3);
    }

    [Fact]
    public void RateLimiter_DeduplicatesQueuedMessagesAndEnforcesCooldown()
    {
        var limiter = new ChatRateLimiter(3.5);
        Assert.True(limiter.Enqueue("First message"));
        Assert.False(limiter.Enqueue("First message"));
        Assert.True(limiter.Enqueue("Second message"));
        Assert.Equal(2, limiter.PendingCount);

        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        Assert.True(limiter.TryDequeue(t0, out string msg1));
        Assert.Equal("First message", msg1);

        Assert.False(limiter.TryDequeue(t0.AddSeconds(3.1), out _));
        Assert.False(limiter.TryDequeue(t0.AddSeconds(3.49), out _));
        Assert.True(limiter.TryDequeue(t0.AddSeconds(3.5), out string msg2));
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

    [Fact]
    public void TemplateFormatter_FormatsAndTruncatesToMax100Chars()
    {
        var now = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        var state = new BeaconState
        {
            RoomCode = "ABCDEF",
            Region = "VeryLongCustomRegionNameThatPushesMessageOverLimit",
            Status = BeaconStatus.InLobby,
            Players = 14,
            MaxPlayers = 15,
            Map = "Polus",
            ModName = "EndlessHostRolesExtraLongName",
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

        Assert.True(msg.Length <= 100);
        Assert.Contains("ABCDEF", msg);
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

    [Fact]
    public void RehostBackoffPlanner_CapsAtFiveRetries()
    {
        var planner = new RehostBackoffPlanner(new Random(42));
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);

        for (int i = 1; i <= 5; i++)
        {
            Assert.True(planner.ScheduleRetry(t0));
            Assert.Equal(i, planner.ConsecutiveRetries);
            Assert.True(planner.IsPending);
            Assert.False(planner.PollDue(t0.AddSeconds(4.9)));
            Assert.True(planner.PollDue(t0.AddSeconds(10.1)));
        }

        Assert.False(planner.ScheduleRetry(t0));
    }

    [Fact]
    public void RehostBackoffPlanner_RetriesAfterFailureAndDetectsTimeout()
    {
        var planner = new RehostBackoffPlanner(new Random(7));
        var t0 = new DateTimeOffset(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);

        Assert.True(planner.NotifyAttemptFailed(t0));
        Assert.Equal(1, planner.ConsecutiveRetries);
        Assert.True(planner.PollDue(t0.AddSeconds(11)));
        Assert.True(planner.IsAttemptInFlight);
        Assert.False(planner.IsAttemptTimedOut(t0.AddSeconds(25)));
        Assert.True(planner.IsAttemptTimedOut(t0.AddSeconds(31)));

        // Timeout or async failure schedules attempt 2..5
        for (int attempt = 2; attempt <= 5; attempt++)
        {
            Assert.True(planner.NotifyAttemptFailed(t0.AddSeconds(31 + attempt * 20)));
            Assert.Equal(attempt, planner.ConsecutiveRetries);
            Assert.True(planner.PollDue(t0.AddSeconds(42 + attempt * 20)));
        }

        // 6th failure stops retrying
        Assert.False(planner.NotifyAttemptFailed(t0.AddSeconds(200)));
        planner.Reset();
        Assert.Equal(0, planner.ConsecutiveRetries);
        Assert.False(planner.IsPending);
        Assert.False(planner.IsAttemptInFlight);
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
        var limiter = new ChatRateLimiter(4.0);
        limiter.UpdateMinInterval(1.0);
        Assert.Equal(3.2, limiter.MinIntervalSeconds, 3);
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
}
