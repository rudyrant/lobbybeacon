namespace LobbyBeacon.Core;

public enum BeaconConversionPhase
{
    TargetClosed,
    HostFullPaused,
    ColdStaging,
    BatchDrop,
    WarmRefill
}

public readonly record struct BeaconConversionDecision(
    BeaconConversionPhase Phase,
    bool AllowAutomatedChat,
    bool AllowSlotRotation,
    bool AllowStartSpamKick,
    bool HideTargetPlayerCount,
    bool UseBatchDropTemplate,
    bool ShouldTriggerBatchAnnouncement,
    bool ShouldFlushRehost,
    double EffectiveReminderSeconds)
{
    public string PhaseKey => Phase switch
    {
        BeaconConversionPhase.TargetClosed => "target_closed",
        BeaconConversionPhase.HostFullPaused => "host_full_paused",
        BeaconConversionPhase.ColdStaging => "cold_staging",
        BeaconConversionPhase.BatchDrop => "batch_drop",
        BeaconConversionPhase.WarmRefill => "warm_refill",
        _ => "unknown"
    };
}

public sealed class BeaconConversionPlanner
{
    public const double BatchDropReminderSeconds = 15.0;
    public const double BatchMinDrainSeconds = 15.0;

    private DateTimeOffset? _earlyHoldSinceUtc;
    private DateTimeOffset? _batchDropStartedUtc;
    private bool _flushRehostRequested;

    public bool IsBatchDropActive => _batchDropStartedUtc.HasValue;

    public void ResetForNewLobby()
    {
        _earlyHoldSinceUtc = null;
        _batchDropStartedUtc = null;
        _flushRehostRequested = false;
    }

    public BeaconConversionDecision Evaluate(
        string targetEffectiveStatus,
        bool hasValidRoomCode,
        int targetPlayers,
        int beaconPlayers,
        DateTimeOffset nowUtc,
        bool batchDropEnabled,
        int coldHostMaxPlayers,
        int warmHostPausePlayers,
        int batchTriggerPlayers,
        int batchEarlyTriggerPlayers,
        int batchEarlyHoldSeconds,
        int batchDropDurationSeconds,
        int warmMinPlayersForChat,
        double configuredReminderSeconds)
    {
        double baseReminder = Math.Max(5.0, configuredReminderSeconds);

        if (targetEffectiveStatus == BeaconStatus.Closed || !hasValidRoomCode)
        {
            ResetForNewLobby();
            return new BeaconConversionDecision(
                Phase: BeaconConversionPhase.TargetClosed,
                AllowAutomatedChat: false,
                AllowSlotRotation: false,
                AllowStartSpamKick: false,
                HideTargetPlayerCount: true,
                UseBatchDropTemplate: false,
                ShouldTriggerBatchAnnouncement: false,
                ShouldFlushRehost: false,
                EffectiveReminderSeconds: baseReminder);
        }

        int pauseThreshold = Math.Max(2, warmHostPausePlayers);
        if (targetPlayers >= pauseThreshold)
        {
            ResetForNewLobby();
            return new BeaconConversionDecision(
                Phase: BeaconConversionPhase.HostFullPaused,
                AllowAutomatedChat: false,
                AllowSlotRotation: false,
                AllowStartSpamKick: false,
                HideTargetPlayerCount: false,
                UseBatchDropTemplate: false,
                ShouldTriggerBatchAnnouncement: false,
                ShouldFlushRehost: false,
                EffectiveReminderSeconds: baseReminder);
        }

        int coldCap = Math.Clamp(coldHostMaxPlayers, 0, Math.Max(0, pauseThreshold - 1));
        bool hostIsCold = targetPlayers <= coldCap;

        if (!hostIsCold)
        {
            ResetForNewLobby();
            bool warmCanChat = AutoChatPolicy.MeetsPlayerThreshold(beaconPlayers, warmMinPlayersForChat);
            return new BeaconConversionDecision(
                Phase: BeaconConversionPhase.WarmRefill,
                AllowAutomatedChat: warmCanChat,
                AllowSlotRotation: true,
                AllowStartSpamKick: true,
                HideTargetPlayerCount: false,
                UseBatchDropTemplate: false,
                ShouldTriggerBatchAnnouncement: false,
                ShouldFlushRehost: false,
                EffectiveReminderSeconds: baseReminder);
        }

        if (!batchDropEnabled)
        {
            ResetForNewLobby();
            bool coldCanChat = AutoChatPolicy.MeetsPlayerThreshold(beaconPlayers, warmMinPlayersForChat);
            return new BeaconConversionDecision(
                Phase: BeaconConversionPhase.WarmRefill,
                AllowAutomatedChat: coldCanChat,
                AllowSlotRotation: true,
                AllowStartSpamKick: true,
                HideTargetPlayerCount: true,
                UseBatchDropTemplate: false,
                ShouldTriggerBatchAnnouncement: false,
                ShouldFlushRehost: false,
                EffectiveReminderSeconds: baseReminder);
        }

        if (_batchDropStartedUtc is DateTimeOffset dropStarted)
        {
            double dropElapsed = Math.Max(0, (nowUtc - dropStarted).TotalSeconds);
            double dropDuration = Math.Max(BatchMinDrainSeconds, batchDropDurationSeconds);
            bool waveDrained = dropElapsed >= BatchMinDrainSeconds && beaconPlayers <= 2;
            bool waveTimedOut = dropElapsed >= dropDuration;

            if ((waveDrained || waveTimedOut) && !_flushRehostRequested)
            {
                _flushRehostRequested = true;
                return new BeaconConversionDecision(
                    Phase: BeaconConversionPhase.BatchDrop,
                    AllowAutomatedChat: false,
                    AllowSlotRotation: false,
                    AllowStartSpamKick: false,
                    HideTargetPlayerCount: true,
                    UseBatchDropTemplate: true,
                    ShouldTriggerBatchAnnouncement: false,
                    ShouldFlushRehost: true,
                    EffectiveReminderSeconds: BatchDropReminderSeconds);
            }

            return new BeaconConversionDecision(
                Phase: BeaconConversionPhase.BatchDrop,
                AllowAutomatedChat: !_flushRehostRequested && beaconPlayers >= 2,
                AllowSlotRotation: false,
                AllowStartSpamKick: true,
                HideTargetPlayerCount: true,
                UseBatchDropTemplate: true,
                ShouldTriggerBatchAnnouncement: false,
                ShouldFlushRehost: false,
                EffectiveReminderSeconds: BatchDropReminderSeconds);
        }

        int triggerCount = Math.Clamp(batchTriggerPlayers, 2, 15);
        int earlyCount = Math.Clamp(batchEarlyTriggerPlayers, 2, triggerCount);
        double earlyHold = Math.Max(10, batchEarlyHoldSeconds);

        if (beaconPlayers >= earlyCount)
            _earlyHoldSinceUtc ??= nowUtc;
        else
            _earlyHoldSinceUtc = null;

        bool hitFullTarget = beaconPlayers >= triggerCount;
        bool hitEarlySafetyValve = _earlyHoldSinceUtc is DateTimeOffset holdSince &&
            (nowUtc - holdSince).TotalSeconds >= earlyHold;

        if (hitFullTarget || hitEarlySafetyValve)
        {
            _batchDropStartedUtc = nowUtc;
            _earlyHoldSinceUtc = null;
            _flushRehostRequested = false;
            return new BeaconConversionDecision(
                Phase: BeaconConversionPhase.BatchDrop,
                AllowAutomatedChat: true,
                AllowSlotRotation: false,
                AllowStartSpamKick: true,
                HideTargetPlayerCount: true,
                UseBatchDropTemplate: true,
                ShouldTriggerBatchAnnouncement: true,
                ShouldFlushRehost: false,
                EffectiveReminderSeconds: BatchDropReminderSeconds);
        }

        return new BeaconConversionDecision(
            Phase: BeaconConversionPhase.ColdStaging,
            AllowAutomatedChat: false,
            AllowSlotRotation: false,
            AllowStartSpamKick: false,
            HideTargetPlayerCount: true,
            UseBatchDropTemplate: false,
            ShouldTriggerBatchAnnouncement: false,
            ShouldFlushRehost: false,
            EffectiveReminderSeconds: baseReminder);
    }
}

public static class AdaptiveMapPolicy
{
    public static string SelectDesiredMap(
        bool enabled,
        string preferredWarmMap,
        string coldMap,
        string targetEffectiveStatus,
        bool hasValidRoomCode,
        int targetPlayers,
        int coldHostMaxPlayers,
        int warmHostMapPlayers,
        string? currentMapName)
    {
        string warm = BeaconLobbyPreferences.TryParseMap(preferredWarmMap, out _, out string canonicalWarm)
            ? canonicalWarm
            : "Polus";
        if (!enabled || targetEffectiveStatus == BeaconStatus.Closed || !hasValidRoomCode)
            return warm;

        string cold = BeaconLobbyPreferences.TryParseMap(coldMap, out _, out string canonicalCold)
            ? canonicalCold
            : "Skeld";

        int coldCap = Math.Max(0, coldHostMaxPlayers);
        int warmMin = Math.Max(coldCap + 1, warmHostMapPlayers);

        if (targetPlayers <= coldCap)
            return cold;

        if (targetPlayers >= warmMin)
            return warm;

        if (!string.IsNullOrWhiteSpace(currentMapName) &&
            string.Equals(currentMapName, cold, StringComparison.OrdinalIgnoreCase))
            return cold;

        return warm;
    }
}
