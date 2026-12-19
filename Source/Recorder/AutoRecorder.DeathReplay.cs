namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {
    private static void UpdateDeathReplayRecording(Level level, Player player, QolSettings settings) {
        if (!settings.DeathReplayEnabled) {
            if (deathReplayCurrent is not null)
                DiscardDeathReplayRecording();
            return;
        }
        if (manualSlSuspended) return;
        if (PlayerLifecycle.InDeathSequence) return;
        if (level.Paused && !MicroblocksQolUtilsModule.Settings.RecordingKeepPausedFrames) {
            SuspendDeathReplayForPause();
            return;
        }
        // Begin on the black frame where the next scene starts fading in.
        if (deathReplayCurrent is null
            && (PlayerLifecycle.IsControllable(level, player) || level.Wipe is ScreenWipe { WipeIn: true }))
            StartDeathReplayRecording();
        NativeRoomRecording? recording = deathReplayCurrent;
        if (recording is null) return;

        if (deathReplayPauseSuspended && PlayerLifecycle.IsControllable(level, player) && PauseOverlayCleared(level)) {
            ResumeDeathReplayAfterPause(recording);
        } else if (deathReplayWaitingForStablePlayer && PlayerLifecycle.IsControllable(level, player)) {
            StartDeathReplayBranchAtCurrentTime();
        }

        if (deathReplayBranchActive && reconstructBgm)
            ObserveDeathReplayMusicTimeline(recording);
    }

    private static void StartDeathReplayRecording() {
        string tempRoot = Path.Combine(ResolveRecordingRoot(), ".working", Sanitize(runKey));
        Directory.CreateDirectory(tempRoot);
        string path = Path.Combine(tempRoot,
            $"death-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.mkv");
        deathReplayCurrent = NativeRoomRecording.Start(path);
        if (deathReplayCurrent is null) return;
        ResetDeathReplayState(waitForStablePlayer: false, keepRecording: true);
        StartDeathReplayBranchAtCurrentTime();
    }

    private static void StartDeathReplayBranchAtCurrentTime(bool seamlessFromPrevious = false) {
        NativeRoomRecording? recording = deathReplayCurrent;
        if (recording is null) return;
        deathReplayBranchStartSeconds = recording.TimelineTimeSeconds;
        deathReplayMusicStart = MusicPosition.Read();
        deathReplayBranchSeamlessFromPrevious = seamlessFromPrevious;
        deathReplayBranchRoomName = recordingRoomName ?? "";
        deathReplayBranchRhythmSensitive = recordingRoomRhythmSensitive;
        deathReplayBranchActive = true;
        deathReplayWaitingForStablePlayer = false;
    }

    private static void ObserveDeathReplayMusicTimeline(NativeRoomRecording recording) {
        double now = recording.TimelineTimeSeconds;
        MusicPosition observed = MusicPosition.Read();
        bool eventChanged = !string.Equals(observed.Event, deathReplayMusicStart.Event, StringComparison.Ordinal);
        int expectedTimeline = deathReplayMusicStart.TimelineMilliseconds
            + (int)Math.Round(Math.Max(0, now - deathReplayBranchStartSeconds) * 1_000.0);
        bool timelineJumped = observed.Event.Length > 0
            && Math.Abs((long)observed.TimelineMilliseconds - expectedTimeline)
                > MusicTimelineDiscontinuityMilliseconds;
        if (!eventChanged && !timelineJumped) return;

        RecordingClip? completed = CurrentDeathReplayClip(now);
        if (completed is not null) DeathReplayPrefix.Add(completed);
        deathReplayBranchStartSeconds = now;
        deathReplayMusicStart = observed;
        deathReplayBranchSeamlessFromPrevious = false;
    }

    private static void QueueDeathReplay(NativeRoomRecording recording) {
        if (PlayerLifecycle.DeathEpoch == deathReplayQueuedEpoch
            || !MicroblocksQolUtilsModule.Settings.DeathReplayEnabled) return;

        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        double end = recording.TimelineTimeSeconds;
        double start = Math.Min(deathReplayClipStartSeconds, end);
        double windowSeconds = end - start;
        if (windowSeconds <= 0) return;
        List<RecordingClip> clips = CaptureRecentDeathReplayClips(recording, windowSeconds);
        bool unedited = !settings.RecordingEditingEnabled;
        if (unedited) {
            clips = [new(recording.Path, start, windowSeconds, "", 0, BgmFollowsVideo: true)];
        }
        if (clips.Count == 0) return;
        // Mark the death consumed only once it actually produced an export.
        deathReplayQueuedEpoch = PlayerLifecycle.DeathEpoch;

        PendingDeathReplays.Add(new PendingDeathReplay(
            clips,
            DateTime.Now,
            areaSid,
            deathReplayDeathRoom.Length > 0 ? deathReplayDeathRoom : "room",
            !unedited && reconstructBgm,
            !unedited && settings.RecordingRemoveFreezeFrames
        ));
        int retentionCount = Math.Max(0, settings.DeathReplayRetentionCount);
        if (retentionCount > 0 && PendingDeathReplays.Count > retentionCount) {
            PendingDeathReplays.RemoveRange(0, PendingDeathReplays.Count - retentionCount);
        }
    }

    private static RecordingClip? CurrentDeathReplayClip(double endSeconds, double minimumDuration = MinimumClipSeconds) {
        NativeRoomRecording? recording = deathReplayCurrent;
        if (recording is null || !deathReplayBranchActive) return null;
        double duration = endSeconds - deathReplayBranchStartSeconds;
        if (duration <= 0 || duration < minimumDuration) return null;
        return new RecordingClip(
            recording.Path,
            Math.Max(0, deathReplayBranchStartSeconds),
            duration,
            deathReplayMusicStart.Event,
            deathReplayMusicStart.TimelineMilliseconds,
            deathReplayBranchSeamlessFromPrevious,
            BgmFollowsVideo: deathReplayBranchRhythmSensitive,
            RoomName: deathReplayBranchRoomName,
            RhythmSensitive: deathReplayBranchRhythmSensitive
        );
    }

    private static List<RecordingClip> CaptureCurrentDeathReplayClips(NativeRoomRecording recording) {
        List<RecordingClip> clips = [.. DeathReplayPrefix];
        RecordingClip? currentClip = CurrentDeathReplayClip(recording.TimelineTimeSeconds);
        if (currentClip is not null) clips.Add(currentClip);
        return clips;
    }

    private static List<RecordingClip> CaptureRecentDeathReplayClips(
        NativeRoomRecording recording,
        double seconds
    ) {
        return CaptureRecentClips(CaptureCurrentDeathReplayClips(recording), seconds);
    }

    private static void FinalizeDeathReplayCapture() {
        NativeRoomRecording? recording = deathReplayCurrent;
        if (recording is not null) QueueDeathReplay(recording);
        deathReplayCurrent = null;
        if (recording is not null) {
            FinishStoppedRecording(recording, recording.StopAsync(), TakeDeathReplayJobs());
        }
        ResetDeathReplayState(waitForStablePlayer: true);
    }

    private static void DiscardDeathReplayRecording() {
        NativeRoomRecording? recording = deathReplayCurrent;
        deathReplayCurrent = null;
        if (recording is not null) FinishStoppedRecording(recording, recording.StopAsync(), []);
        PendingDeathReplays.Clear();
        ResetDeathReplayState(waitForStablePlayer: false);
    }

    private static List<RecordingFinalizationJob> TakeDeathReplayJobs() {
        int retentionCount = Math.Max(0, MicroblocksQolUtilsModule.Settings.DeathReplayRetentionCount);
        IEnumerable<PendingDeathReplay> retained = retentionCount > 0
            ? PendingDeathReplays.TakeLast(retentionCount)
            : PendingDeathReplays;
        List<RecordingFinalizationJob> jobs = retained.Select(death => {
            string area = Sanitize(death.AreaSid);
            string room = Sanitize(death.Room);
            string unique = Guid.NewGuid().ToString("N")[..8];
            string fileName = $"{death.OccurredAt:yyyyMMdd-HHmmss-fff}-{room}-death-{unique}.mp4";
            string output = Path.Combine(DeathReplayRoot, area, fileName);
            return new RecordingFinalizationJob(death.Clips, output, "死亡回放", death.ReconstructBgm,
                death.RemoveFreezeFrames, PreferVideoCopy: true,
                RecordedAtUnixMs: new DateTimeOffset(death.OccurredAt).ToUnixTimeMilliseconds());
        }).ToList();
        PendingDeathReplays.Clear();
        return jobs;
    }

    private static void ResetDeathReplayState(bool waitForStablePlayer, bool keepRecording = false) {
        DeathReplayPrefix.Clear();
        deathReplayBranchStartSeconds = 0;
        deathReplayMusicStart = default;
        deathReplayBranchActive = false;
        deathReplayBranchSeamlessFromPrevious = false;
        deathReplayWaitingForStablePlayer = waitForStablePlayer;
        deathReplayPauseSuspended = false;
        deathReplayPauseResumeAfterMediaSeconds = null;
        deathReplayClipStartSeconds = 0;
        deathReplayDeathRoom = "";
        deathReplayQueuedEpoch = PlayerLifecycle.DeathEpoch;
        if (!keepRecording) deathReplayCurrent = null;
    }
}
