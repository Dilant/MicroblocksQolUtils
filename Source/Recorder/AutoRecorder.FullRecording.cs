using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {
    private static void UpdateFullRecording(Level level, Player player, QolSettings settings) {
        if (pendingRecordingStop is not null) return;
        if (!fullRecordingEnabled) {
            if (current is not null) DiscardCurrentRecording();
            return;
        }
        if (manualSlSuspended) return;
        if (level.Paused && !MicroblocksQolUtilsModule.Settings.RecordingKeepPausedFrames) {
            SuspendForPause();
            return;
        }
        if (current is null && PlayerLifecycle.IsControllable(level, player)) StartRunRecording(level);
        NativeRoomRecording? recording = current;
        if (recording is null) return;

        if (pauseSuspended && PlayerLifecycle.IsControllable(level, player) && PauseOverlayCleared(level)) {
            ResumeFullRecordingAfterPause(recording);
        } else if (waitingForStablePlayer && PlayerLifecycle.IsControllable(level, player)) {
            StartBranchAtCurrentTime(seamlessFromPrevious: resumeFromSavedState);
        }

        if (branchActive && reconstructBgm)
            ObserveMusicTimeline(recording);

        if (transitioningRoom) {
            if (level.Transitioning) return;
            transitioningRoom = false;
            respawnAnchor = new RecordingTimelineSnapshot(CaptureCurrentClips(recording));
            observedRespawnPoint = level.Session.RespawnPoint;
        }

        Vector2? respawn = level.Session.RespawnPoint;
        if (branchActive && RespawnPointChanged(observedRespawnPoint, respawn)) {
            respawnAnchor = new RecordingTimelineSnapshot(CaptureCurrentClips(recording));
            RecordingTransitionAutoSave.Queue(level, level.Session.Level);
        }
        observedRespawnPoint = respawn;
    }

    internal static void BreakForUntrackedLoad(Level level) {
        if (current is null) return;
        // There is no recorded route to this state. Start a new prefix instead
        // of fabricating a seamless connection from an unrelated recording.
        ActivePrefix.Clear(); respawnAnchor = null;
        branchActive = false; waitingForStablePlayer = true;
        resumeFromSavedState = false; pendingDeathBranch = false;
        transitioningRoom = false;
        observedRespawnPoint = level.Session.RespawnPoint;
        Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder", "Loaded state has no matching recording prefix; starting a discontinuous recording segment.");
    }

    private static void StartBranchAtCurrentTime(bool seamlessFromPrevious = false) {
        NativeRoomRecording? recording = current;
        if (recording is null) return;
        ResolvePendingDeathBranch();
        if (waitingForStablePlayer) RecordingDeathAudio.StopRemainder();
        branchStartSeconds = recording.TimelineTimeSeconds;
        branchMusicStart = MusicPosition.Read();
        branchSeamlessFromPrevious = seamlessFromPrevious;
        branchRoomName = recordingRoomName ?? "";
        branchRhythmSensitive = recordingRoomRhythmSensitive;
        branchActive = true;
        waitingForStablePlayer = false;
        resumeFromSavedState = false;
    }

    private static void ResolvePendingDeathBranch() {
        if (!pendingDeathBranch) return;
        ActivePrefix.Clear();
        if (respawnAnchor is not null) ActivePrefix.AddRange(respawnAnchor.Clips);
        pendingDeathBranch = false;
    }

    private static void ObserveMusicTimeline(NativeRoomRecording recording) {
        double now = recording.TimelineTimeSeconds;
        MusicPosition observed = MusicPosition.Read();
        bool eventChanged = !string.Equals(observed.Event, branchMusicStart.Event, StringComparison.Ordinal);
        int expectedTimeline = branchMusicStart.TimelineMilliseconds
            + (int)Math.Round(Math.Max(0, now - branchStartSeconds) * 1_000.0);
        bool timelineJumped = observed.Event.Length > 0
            && Math.Abs((long)observed.TimelineMilliseconds - expectedTimeline)
                > MusicTimelineDiscontinuityMilliseconds;
        if (!eventChanged && !timelineJumped) return;

        RecordingClip? completed = CurrentClip(now);
        if (completed is not null) ActivePrefix.Add(completed);
        branchStartSeconds = now;
        branchMusicStart = observed;
        branchSeamlessFromPrevious = false;
    }

    private static void FinalizeCurrent(Level level) {
        NativeRoomRecording? recording = current;
        if (recording is null
            || !string.Equals(RunKey(level), runKey, StringComparison.Ordinal)) {
            return;
        }
        List<RecordingClip> clips = [.. ActivePrefix];
        if (branchActive) {
            RecordingClip? finalClip = CurrentClip(recording.TimelineTimeSeconds);
            if (finalClip is not null) clips.Add(finalClip);
        }
        SealedPendingPlan? plan = SealRecordingManifest(recording, clips);
        long recordedAtUnixMs = RecordingPending.CreatedAtUnixMs(recording.Path);
        if (recordedAtUnixMs <= 0) recordedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        current = null;
        List<RecordingFinalizationJob> jobs = [];
        if (plan is not null) {
            lastOutput = plan.Output;
            jobs.Insert(0, new RecordingFinalizationJob(plan.Clips, plan.Output,
                SessionState.Automatic ? "自动录像" : "手动录像", plan.ReconstructBgm, plan.RemoveFreezeFrames,
                PreferVideoCopy: plan.Unedited, RecordedAtUnixMs: recordedAtUnixMs));
        }
        Task stop = recording.StopAsync();
        FinishStoppedRecording(recording, stop, jobs, plan?.Options);
        ResetFullRecordingState();
    }

    private static RecordingClip? CurrentClip(double endSeconds, double minimumDuration = MinimumClipSeconds) {
        NativeRoomRecording? recording = current;
        if (recording is null || !branchActive) return null;
        double duration = endSeconds - branchStartSeconds;
        if (duration <= 0 || duration < minimumDuration) return null;
        return new RecordingClip(
            recording.Path,
            Math.Max(0, branchStartSeconds),
            duration,
            branchMusicStart.Event,
            branchMusicStart.TimelineMilliseconds,
            branchSeamlessFromPrevious,
            BgmFollowsVideo: branchRhythmSensitive,
            RoomName: branchRoomName,
            RhythmSensitive: branchRhythmSensitive
        );
    }

    private static List<RecordingClip> CaptureCurrentClips(NativeRoomRecording recording) {
        List<RecordingClip> clips = [.. ActivePrefix];
        RecordingClip? currentClip = CurrentClip(recording.TimelineTimeSeconds);
        if (currentClip is not null) clips.Add(currentClip);
        return clips;
    }

    private static List<RecordingClip> CaptureRecentClips(
        IReadOnlyList<RecordingClip> source,
        double seconds
    ) {
        List<RecordingClip> result = [];
        double remaining = Math.Max(0d, seconds);
        foreach (RecordingClip clip in source.Reverse()) {
            if (remaining <= 0) break;
            double duration = Math.Min(remaining, clip.DurationSeconds);
            if (duration <= 0) continue;
            result.Insert(0, clip.RetainTail(duration));
            remaining -= duration;
        }
        return result;
    }

    private static void DiscardCurrentRecording() {
        RecordingTransitionAutoSave.Reset();
        NativeRoomRecording? recording = current;
        current = null;
        if (recording is not null) {
            FinishStoppedRecording(recording, recording.StopAsync(), []);
        }
        ActivePrefix.Clear();
        respawnAnchor = null;
        branchActive = false;
        branchSeamlessFromPrevious = false;
        waitingForStablePlayer = false;
        pauseSuspended = false;
        pauseResumeAfterMediaSeconds = null;
        transitioningRoom = false;
    }

    private static void StopAndReset(bool deleteSource) {
        NativeRoomRecording? recording = current;
        NativeRoomRecording? deathRecording = deathReplayCurrent;
        if (deleteSource && deathRecording is not null) QueueDeathReplay(deathRecording);
        current = null;
        deathReplayCurrent = null;
        if (recording is not null) {
            Task stop = recording.StopAsync();
            if (deleteSource) FinishStoppedRecording(recording, stop, []);
        }
        if (deathRecording is not null) {
            Task stop = deathRecording.StopAsync();
            if (deleteSource) FinishStoppedRecording(deathRecording, stop, TakeDeathReplayJobs());
        }
        pendingRecordingStop = null;
        continuingGoldenExit = null;
        SessionState.ResetRun();
        ResetTimelineState();
    }
}
