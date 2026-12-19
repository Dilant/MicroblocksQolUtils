using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {
    internal static void SuspendForInternalSave(ulong timestamp) {
        if (current is { } full && branchActive) {
            RecordingClip? clip = CurrentClip(full.FrameTimeAt(timestamp, roundUp: false), 0d);
            if (clip is not null) ActivePrefix.Add(clip);
            saveSuspendedFull = full;
            branchActive = false;
            respawnAnchor = new RecordingTimelineSnapshot(ActivePrefix.ToArray());
        }
        if (deathReplayCurrent is { } death && deathReplayBranchActive) {
            RecordingClip? clip = CurrentDeathReplayClip(death.FrameTimeAt(timestamp, roundUp: false), 0d);
            if (clip is not null) DeathReplayPrefix.Add(clip);
            saveSuspendedDeath = death;
            deathReplayBranchActive = false;
        }
    }

    internal static void SuspendForExternalOperation() {
        if (manualSlSuspended || RecordingSavePause.Active) return;
        SuspendForManualSl();
    }

    internal static void SuspendForManualSl(bool loading = false) {
        if (current is null && deathReplayCurrent is null) return;
        manualSlSeamless = !loading;
        if (manualSlSuspended) return;
        if (current is { } full && CurrentClip(full.TimelineTimeSeconds, 0) is { } clip)
            ActivePrefix.Add(clip);
        if (deathReplayCurrent is { } death && CurrentDeathReplayClip(death.TimelineTimeSeconds, 0) is { } deathClip)
            DeathReplayPrefix.Add(deathClip);
        branchActive = deathReplayBranchActive = false;
        manualSlSuspended = true;
        // Loading rewinds the death, so end the replay on this frame and start the next one here.
        if (loading && PlayerLifecycle.Rewind().LeftDying) {
            FinalizeDeathReplayCapture();
            if (MicroblocksQolUtilsModule.Settings.DeathReplayEnabled) {
                StartDeathReplayRecording();
                deathReplayBranchActive = false;
            }
        }
    }

    internal static void ManualSlPresented(ulong timestamp) {
        if (!CapturePresentationGate.AcceptGameplay || !manualSlSuspended || SpeedrunToolAutoSave.ManualOperationActive
            || Engine.Scene is not Level level || level.Paused
            || level.Wipe is not null || !PauseOverlayCleared(level)
            || level.Tracker.GetEntity<Player>() is not { } player || !PlayerLifecycle.IsControllable(level, player)) return;
        // Observe SRT, never unfreeze it. Resume video at its first clean presented
        // frame, without waiting for a QolHud update or pausing the game ourselves.
        ObserveRoom(level);
        RecordingDeathAudio.StopRemainder();
        if (current is { } full) {
            full.RequestResumeFrame(timestamp);
            StartBranchAtCurrentTime(seamlessFromPrevious: manualSlSeamless || resumeFromSavedState);
            branchStartSeconds = full.EncodedFrameTimeAt(timestamp);
            pauseSuspended = false;
        }
        if (deathReplayCurrent is { } death) {
            death.RequestResumeFrame(timestamp);
            StartDeathReplayBranchAtCurrentTime(seamlessFromPrevious: true);
            deathReplayBranchStartSeconds = death.EncodedFrameTimeAt(timestamp);
            deathReplayPauseSuspended = false;
        }
        manualSlSuspended = false;
    }

    internal static void ResumeAfterInternalSave(ulong timestamp) {
        ResumeAfterInternalSaveFrames(timestamp, timestamp);
    }

    internal static void PrepareInternalSaveResume(ulong timestamp) {
        saveSuspendedFull?.RequestResumeFrame(timestamp);
        saveSuspendedDeath?.RequestResumeFrame(timestamp);
    }

    internal static void StageInternalRecoveryResume() {
        // RestoreTimeline only accepts snapshots from this recording. Keep its
        // prefix closed while the restored scene is rendered, without waiting
        // for QolHud.Update (which runs AFTER the player's next physics step).
        if (current is not null && waitingForStablePlayer && resumeFromSavedState)
            saveSuspendedFull = current;
        if (MicroblocksQolUtilsModule.Settings.DeathReplayEnabled && deathReplayCurrent is null)
            StartDeathReplayRecording();
    }

    internal static bool TryResumeAfterInternalSave() {
        ulong full = saveSuspendedFull?.ResumeFrameTimestamp ?? 0;
        ulong death = saveSuspendedDeath?.ResumeFrameTimestamp ?? 0;
        if (saveSuspendedFull is not null && full == 0 || saveSuspendedDeath is not null && death == 0) return false;
        ResumeAfterInternalSaveFrames(full, death);
        return true;
    }

    private static void ResumeAfterInternalSaveFrames(ulong timestamp, ulong deathTimestamp) {
        if (saveSuspendedFull is { } full && ReferenceEquals(full, current)
            && (!waitingForStablePlayer || resumeFromSavedState)) {
            StartBranchAtCurrentTime(seamlessFromPrevious: true);
            branchStartSeconds = full.EncodedFrameTimeAt(timestamp);
        }
        if (saveSuspendedDeath is { } death && ReferenceEquals(death, deathReplayCurrent) && !deathReplayWaitingForStablePlayer) {
            StartDeathReplayBranchAtCurrentTime(seamlessFromPrevious: true);
            deathReplayBranchStartSeconds = death.EncodedFrameTimeAt(deathTimestamp);
        }
        saveSuspendedFull = saveSuspendedDeath = null;
    }

    internal static void CancelInternalSave() {
        // Do not reopen a stale branch on a scene switch or during unload.
        if (saveSuspendedFull is not null && ReferenceEquals(saveSuspendedFull, current)) waitingForStablePlayer = true;
        if (saveSuspendedDeath is not null && ReferenceEquals(saveSuspendedDeath, deathReplayCurrent)) deathReplayWaitingForStablePlayer = true;
        saveSuspendedFull = saveSuspendedDeath = null;
    }

    private static void SuspendForPause() {
        if (pauseSuspended) return;
        NativeRoomRecording? recording = current;
        if (recording is not null && branchActive) {
            RecordingClip? completed = CurrentClip(recording.TimelineTimeSeconds);
            if (completed is not null) ActivePrefix.Add(completed);
            branchActive = false;
        }
        pauseSuspended = true;
        pauseResumeAfterMediaSeconds = null;
    }

    private static void SuspendDeathReplayForPause() {
        if (deathReplayPauseSuspended) return;
        NativeRoomRecording? recording = deathReplayCurrent;
        if (recording is not null && deathReplayBranchActive) {
            RecordingClip? completed = CurrentDeathReplayClip(recording.TimelineTimeSeconds);
            if (completed is not null) DeathReplayPrefix.Add(completed);
            deathReplayBranchActive = false;
        }
        deathReplayPauseSuspended = true;
        deathReplayPauseResumeAfterMediaSeconds = null;
    }

    private static void ResumeFullRecordingAfterPause(NativeRoomRecording recording) {
        double now = recording.TimelineTimeSeconds;
        if (pauseResumeAfterMediaSeconds is not double clearedAt) {
            pauseResumeAfterMediaSeconds = now;
            return;
        }
        if (now - clearedAt < MinimumClipSeconds) return;
        pauseSuspended = false;
        pauseResumeAfterMediaSeconds = null;
        StartBranchAtCurrentTime(seamlessFromPrevious: true);
    }

    private static void ResumeDeathReplayAfterPause(NativeRoomRecording recording) {
        double now = recording.TimelineTimeSeconds;
        if (deathReplayPauseResumeAfterMediaSeconds is not double clearedAt) {
            deathReplayPauseResumeAfterMediaSeconds = now;
            return;
        }
        if (now - clearedAt < MinimumClipSeconds) return;
        deathReplayPauseSuspended = false;
        deathReplayPauseResumeAfterMediaSeconds = null;
        StartDeathReplayBranchAtCurrentTime(seamlessFromPrevious: true);
    }

    private static void ResetTimelineState() {
        manualSlSuspended = false;
        PlayerLifecycle.ResetRun();
        ResetFullRecordingState();
        runKey = "";
        areaSid = "";
        reconstructBgm = false;
        PendingDeathReplays.Clear();
        ResetDeathReplayState(waitForStablePlayer: false);
    }

    private static void ResetFullRecordingState() {
        pendingDeathBranch = false;
        resumeFromSavedState = false;
        RecordingTransitionAutoSave.Reset();
        ActivePrefix.Clear();
        respawnAnchor = null;
        observedRespawnPoint = null;
        branchStartSeconds = 0;
        branchMusicStart = default;
        branchActive = false;
        branchSeamlessFromPrevious = false;
        waitingForStablePlayer = false;
        pauseSuspended = false;
        pauseResumeAfterMediaSeconds = null;
        transitioningRoom = false;
        fullRecordingEnabled = false;
    }
}
