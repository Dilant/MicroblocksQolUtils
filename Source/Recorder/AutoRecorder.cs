using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static class AutoRecorder {
    private const double MinimumClipSeconds = 0.02;
    private const int MusicTimelineDiscontinuityMilliseconds = 750;
    private const string FullRecordingsDirectory = "full";
    private const string DeathReplaysDirectory = "deaths";

    private static readonly List<RecordingClip> ActivePrefix = [];
    private static readonly List<RecordingClip> DeathReplayPrefix = [];
    private static readonly List<PendingDeathReplay> PendingDeathReplays = [];
    private static readonly object FinalizationProgressLock = new();
    private static readonly Dictionary<long, FinalizationProgressState> ActiveFinalizations = [];
    private static readonly Dictionary<string, FinalizationOutputProgressState> ActiveFinalizationOutputs =
        new(StringComparer.OrdinalIgnoreCase);
    private static NativeRoomRecording? current;
    private static NativeRoomRecording? deathReplayCurrent;
    private static RecordingTimelineSnapshot? respawnAnchor;
    private static Vector2? observedRespawnPoint;
    private static MusicPosition branchMusicStart;
    private static MusicPosition deathReplayMusicStart;
    private static double branchStartSeconds;
    private static double deathReplayBranchStartSeconds;
    private static bool branchSeamlessFromPrevious;
    private static bool deathReplayBranchSeamlessFromPrevious;
    private static string? recordingRoomName;
    private static bool recordingRoomRhythmSensitive;
    private static string branchRoomName = "";
    private static string deathReplayBranchRoomName = "";
    private static bool branchRhythmSensitive;
    private static bool deathReplayBranchRhythmSensitive;
    private static double? pauseResumeAfterMediaSeconds;
    private static double? deathReplayPauseResumeAfterMediaSeconds;
    private static string runKey = "";
    private static string areaSid = "";
    private static bool branchActive;
    private static bool waitingForStablePlayer;
    private static bool pendingDeathBranch;
    private static bool resumeFromSavedState;
    private static bool manualSlSuspended;
    private static bool manualSlSeamless;
    private static bool pauseSuspended;
    private static NativeRoomRecording? saveSuspendedFull, saveSuspendedDeath;
    private static bool transitioningRoom;
    private static bool deathReplayBranchActive;
    private static bool deathReplayWaitingForStablePlayer;
    private static bool deathReplayPauseSuspended;
    private static ulong deathReplayQueuedEpoch;
    private static double deathReplayClipStartSeconds;
    private static string deathReplayDeathRoom = "";
    private static bool fullRecordingEnabled;
    private static bool reconstructBgm;
    private static readonly RecordingSessionState SessionState = new();
    private static PendingRecordingStop? pendingRecordingStop;
    private static Scene? continuingGoldenExit;
    private static int finalizingCount;
    private static int cleanupRunning;
    private static long nextFinalizationId;
    private static long finalizationUpdateSequence;
    private static string lastOutput = "";
    private static string lastCleanupStatus = "—";

    public static bool ManualMode => SessionState.ManualMode;
    public static bool AutoRecordingSuppressed => SessionState.Suppressed;
    public static bool ContinuingAfterGoldenDeath => SessionState.ContinuingAfterDeath;
    public static bool IsRecording => current is not null;
    internal static bool CanSaveTransitionTimeline => current is not null && branchActive
        && !waitingForStablePlayer && !pauseSuspended && !transitioningRoom
        && !SessionState.ContinuingAfterDeath;
    public static bool IsDeathReplayRecording => deathReplayCurrent is not null;
    public static bool IsFullRecordingEnabled => fullRecordingEnabled;
    public static bool IsFinalizing => Volatile.Read(ref finalizingCount) > 0;
    public static bool IsCleaning => Volatile.Read(ref cleanupRunning) != 0;
    public static double CurrentSeconds => current?.MediaTimeSeconds ?? 0;
    public static double DisplaySeconds => CurrentSeconds;
    public static bool HasAudioTap => StatusRecording?.HasAudioTap ?? false;
    public static ulong AudioFramesCaptured => StatusRecording?.Statistics.AudioFramesCaptured ?? 0;
    public static ulong AudioChunksDropped => StatusRecording?.Statistics.AudioChunksDropped ?? 0;
    public static double DeathReplaySeconds => Math.Min(
        deathReplayCurrent?.MediaTimeSeconds ?? 0,
        Math.Clamp(MicroblocksQolUtilsModule.Settings.DeathReplayBufferSeconds, 10, 60)
    );
    public static string CurrentPath => current?.Path ?? "";

    /// <summary>Room, music policy and current wait state of the recording being captured.
    /// Called from the capture callback thread as a best-effort snapshot: room flags are
    /// read atomically; scene checks may lag the callback by a frame.</summary>
    internal static void DescribeCaptureContext(out string room, out bool rhythmSensitive, out string reason) {
        room = Volatile.Read(ref recordingRoomName) ?? "";
        rhythmSensitive = Volatile.Read(ref recordingRoomRhythmSensitive);
        reason = Volatile.Read(ref manualSlSuspended) ? "sl-load"
            : saveSuspendedFull is not null || RecordingSavePause.Active ? "save"
            : Engine.Scene is LevelLoader ? "loading"
            : Engine.Scene is Level level && level.Transitioning ? "transition"
            : "stall";
    }
    public static string LastOutput => lastOutput;
    public static string LastCleanupStatus => lastCleanupStatus;
    public static int PendingDeathReplayCount => PendingDeathReplays.Count;
    private static NativeRoomRecording? StatusRecording => current ?? deathReplayCurrent;
    public static double FinalizationProgress {
        get {
            lock (FinalizationProgressLock) {
                double totalWeight = ActiveFinalizations.Values.Sum(state => state.Weight);
                return totalWeight <= 0d
                    ? 0d
                    : ActiveFinalizations.Values.Sum(state => state.Progress * state.Weight) / totalWeight;
            }
        }
    }
    public static string FinalizationDescription {
        get {
            lock (FinalizationProgressLock) {
                return ActiveFinalizations.Values
                    .OrderByDescending(state => state.UpdateSequence)
                    .Select(state => state.Description)
                    .FirstOrDefault() ?? "视频";
            }
        }
    }
    internal static bool TryGetFinalizationProgress(string output, out double progress, out string description) {
        lock (FinalizationProgressLock) {
            if (ActiveFinalizationOutputs.TryGetValue(Path.GetFullPath(output), out FinalizationOutputProgressState? state)) {
                progress = state.Progress;
                description = state.Description;
                return true;
            }
        }
        progress = 0d;
        description = "";
        return false;
    }
    internal static IReadOnlyList<(string Path, DateTime StartedAt)> FinalizingOutputs {
        get {
            lock (FinalizationProgressLock) {
                return ActiveFinalizationOutputs
                    .Select(pair => (pair.Key, pair.Value.StartedAt))
                    .ToArray();
            }
        }
    }
    public static string RecordingRoot => ResolveRecordingRoot();
    public static string FullRecordingRoot => Path.Combine(ResolveRecordingRoot(), FullRecordingsDirectory);
    public static string AutoRecordingRoot => Path.Combine(ResolveRecordingRoot(), "auto");
    public static string DeathReplayRoot => Path.Combine(ResolveRecordingRoot(), DeathReplaysDirectory);

    public static void Load(string directory) {
        _ = directory;
        On.Celeste.Player.Die += PlayerDie;
        On.Celeste.Level.TransitionTo += LevelTransitionTo;
        On.Celeste.Strawberry.OnCollect += StrawberryOnCollect;
        On.Celeste.Level.CompleteArea_bool_bool_bool += CompleteArea;
        Everest.Events.Level.OnEnd += LevelEnd;
        Everest.Events.Level.OnExit += LevelExitStarted;
        Everest.Events.Celeste.OnExiting += GameExiting;
        Everest.Events.Celeste.OnShutdown += GameExiting;
        Everest.Events.OnCriticalError += CriticalErrorDetected;
        SpeedrunToolBridge.Load();
        RecordingDeathRecovery.Load();
        RecordingDeathAudio.Load();
        CleanupRecordings();
    }

    public static void Unload() {
        Everest.Events.Celeste.OnExiting -= GameExiting;
        Everest.Events.Celeste.OnShutdown -= GameExiting;
        Everest.Events.OnCriticalError -= CriticalErrorDetected;
        RecordingDeathRecovery.Unload();
        RecordingDeathAudio.Unload();
        SpeedrunToolBridge.Unload();
        Everest.Events.Level.OnEnd -= LevelEnd;
        Everest.Events.Level.OnExit -= LevelExitStarted;
        On.Celeste.Strawberry.OnCollect -= StrawberryOnCollect;
        On.Celeste.Level.CompleteArea_bool_bool_bool -= CompleteArea;
        On.Celeste.Level.TransitionTo -= LevelTransitionTo;
        On.Celeste.Player.Die -= PlayerDie;
        SealPendingAndReset();
    }

    public static void Update(Level level) {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        Player? player = level.Tracker.GetEntity<Player>();
        if (player is null) return;
        string key = RunKey(level);
        if (!string.Equals(key, runKey, StringComparison.Ordinal)) {
            // A teleport to another map/area inside the same scene ends the source
            // like any other level exit: keep it for export instead of deleting it.
            if (runKey.Length > 0) SealPendingAndReset();
            BeginRun(level);
        }

        ObserveRoom(level);
        bool carryingGolden = PlayerLifecycle.IsAlive(player) && CarriesGolden(player);
        SessionState.Observe(settings.AutomaticRecording, carryingGolden);
        // Mode changes are explicit user actions; save an existing auto session rather
        // than discarding it or silently changing its ownership.
        if (current is not null && SessionState.Automatic
            && (settings.AutomaticRecording == AutoRecordingMode.Off
                || (SessionState.Kind == RecordingSessionKind.AutoGolden) != (settings.AutomaticRecording == AutoRecordingMode.Golden)))
            RequestStop(level, save: true);
        fullRecordingEnabled = SessionState.Next(carryingGolden || HasUncollectedGolden(level)) != RecordingSessionKind.None;
        UpdateFullRecording(level, player, settings);
        UpdateDeathReplayRecording(level, player, settings);
    }

    public static void AfterEngineUpdate() {
        current?.CheckpointRecovery();
        deathReplayCurrent?.CheckpointRecovery();
        FlushPendingRecordingStop();
        // The lifecycle ends a death replay on the first frame of the next segment
        // (respawn wipe / level entry), then the next replay starts on that same frame.
        if (PlayerLifecycle.AdvanceOnce(Engine.Scene as Level).LeftDying) {
            FinalizeDeathReplayCapture();
            if (MicroblocksQolUtilsModule.Settings.DeathReplayEnabled) StartDeathReplayRecording();
        }
        if (manualSlSuspended && MicroblocksQolUtilsModule.Settings.DeathReplayEnabled && deathReplayCurrent is null) {
            StartDeathReplayRecording();
            deathReplayBranchActive = false;
        }
        // The transition coroutine can finish after QolHud.Update. Arm the save
        // on that SAME completed engine tick, not after another player update.
        if (current is { } recording && transitioningRoom && Engine.Scene is Level level && !level.Transitioning) {
            transitioningRoom = false;
            respawnAnchor = new RecordingTimelineSnapshot(CaptureCurrentClips(recording));
            observedRespawnPoint = level.Session.RespawnPoint;
        }
        RecordingDeathRecovery.AfterEngineUpdate();
        RecordingTransitionAutoSave.AfterEngineUpdate();
    }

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

    public static void StartManual() => SessionState.RequestManual();

    // Legacy API name retained for console/interop; stops the active session of either origin.
    public static void StopManual(Level? level, bool save) {
        if (current is null) {
            SessionState.Stop();
            return;
        }
        RequestStop(level, save);
    }

    private static void RequestStop(Level? level, bool save) {
        if (pendingRecordingStop is not null || current is null) return;
        // Freeze the timeline now, but detach FMOD only after EntityList.Update.
        // Stopping before any respawn/load resolves the death as an ordinary
        // failed attempt, rather than exporting its temporarily retained prefix.
        ResolvePendingDeathBranch();
        List<RecordingClip> clips = CaptureCurrentClips(current);
        ActivePrefix.Clear();
        ActivePrefix.AddRange(clips);
        branchActive = false;
        pendingRecordingStop = new PendingRecordingStop(level, save);
    }

    private static void FlushPendingRecordingStop() {
        PendingRecordingStop? request = pendingRecordingStop;
        pendingRecordingStop = null;
        if (request is null) return;
        if (request.Save && request.Level is not null) FinalizeCurrent(request.Level);
        else DiscardCurrentRecording();
        SessionState.Stop();
    }

    public static void CleanupRecordings() {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        int fullRetentionCount = Math.Max(0, settings.RecordingRetentionCount);
        int autoRetentionCount = Math.Max(0, settings.AutoRecordingRetentionCount);
        int deathRetentionCount = Math.Max(0, settings.DeathReplayRetentionCount);
        int pendingRetentionCount = Math.Max(0, settings.PendingRecordingRetentionCount);
        bool limitsEnabled = HasRetentionLimits(settings);
        if (Interlocked.Exchange(ref cleanupRunning, 1) != 0) return;
        lastCleanupStatus = "清理中";
        _ = Task.Run(() => {
            try {
                string root = ResolveRecordingRoot();
                int deleted = RecordingLibrary.PruneArtifacts(root);
                if (fullRetentionCount > 0) {
                    deleted += DeleteOldCompletedRecordings(root, RecordingLibraryKind.Full, fullRetentionCount);
                }
                if (autoRetentionCount > 0) {
                    deleted += DeleteOldCompletedRecordings(root, RecordingLibraryKind.Automatic, autoRetentionCount);
                }
                if (deathRetentionCount > 0) {
                    deleted += DeleteOldCompletedRecordings(root, RecordingLibraryKind.DeathReplay, deathRetentionCount);
                }
                if (pendingRetentionCount > 0) {
                    deleted += DeleteOldPendingRecordings(root, pendingRetentionCount);
                }
                lastCleanupStatus = deleted > 0
                    ? $"已清理 {deleted} 个"
                    : limitsEnabled ? "无需清理" : "未启用保留上限";
            } catch (Exception exception) {
                lastCleanupStatus = "清理失败";
                Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/Cleanup");
            } finally {
                Volatile.Write(ref cleanupRunning, 0);
            }
        });
    }

    internal static bool HasRetentionLimits(QolSettings settings) =>
        settings.RecordingRetentionCount > 0 || settings.AutoRecordingRetentionCount > 0
        || settings.DeathReplayRetentionCount > 0 || settings.PendingRecordingRetentionCount > 0;

    public static RecordingTimelineSnapshot? CaptureTimeline(Level level) {
        NativeRoomRecording? recording = current;
        if (recording is null
            || (!branchActive && !manualSlSuspended && !ReferenceEquals(recording, saveSuspendedFull))
            || !string.Equals(RunKey(level), runKey, StringComparison.Ordinal)) {
            return null;
        }
        return new RecordingTimelineSnapshot(
            CaptureCurrentClips(recording),
            respawnAnchor?.Clips.ToArray(),
            RecordingTransitionAutoSave.CurrentVersionId,
            recording.Path
        ).Copy();
    }

    public static void RestoreTimeline(Level level, RecordingTimelineSnapshot snapshot) => TryRestoreTimeline(level, snapshot);

    internal static bool TryRestoreTimeline(Level level, RecordingTimelineSnapshot snapshot) {
        NativeRoomRecording? recording = current;
        if (recording is null || pendingRecordingStop is not null) return false;
        if (!string.Equals(RunKey(level), runKey, StringComparison.Ordinal)) return false;
        if (snapshot.RecordingSource is { } source && !string.Equals(source, recording.Path, StringComparison.OrdinalIgnoreCase)
            || snapshot.RecordingSource is null && snapshot.Clips.Count == 0
            || snapshot.Clips.Any(clip => !string.Equals(clip.Source, recording.Path, StringComparison.OrdinalIgnoreCase))
            || snapshot.RespawnAnchorClips?.Any(clip => !string.Equals(clip.Source, recording.Path, StringComparison.OrdinalIgnoreCase)) is true) {
            Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder", "Ignored SpeedrunTool timeline from another recording session.");
            return false;
        }
        pendingDeathBranch = false;
        if (!MicroblocksQolUtilsModule.Settings.RecordingKeepFailedAttempts) {
            ActivePrefix.Clear();
            ActivePrefix.AddRange(snapshot.Clips);
        }
        RecordingDeathAudio.StopRemainder();
        respawnAnchor = snapshot.RespawnAnchorClips is null
            ? null
            : new RecordingTimelineSnapshot(snapshot.RespawnAnchorClips.ToArray());
        branchActive = false;
        branchSeamlessFromPrevious = false;
        waitingForStablePlayer = true;
        pauseSuspended = false;
        transitioningRoom = false;
        resumeFromSavedState = true;
        observedRespawnPoint = level.Session.RespawnPoint;
        return true;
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

    private static PlayerDeadBody? PlayerDie(
        On.Celeste.Player.orig_Die orig,
        Player self,
        Vector2 direction,
        bool evenIfInvincible,
        bool registerDeathInStats
    ) {
        PlayerDeadBody? body = orig(self, direction, evenIfInvincible, registerDeathInStats);
        if (body is null) return body;
        RecordingTransitionAutoSave.Cancel();
        // Every real death is registered; the lifecycle owns the phase from here.
        PlayerLifecycle.NotifyDeath(self.Scene as Level);

        if (deathReplayCurrent is { } deathReplay) {
            // ESC -> retry kills the player while paused, so reopen the branch here,
            // or the death cutscene is never captured.
            if (!deathReplayBranchActive) StartDeathReplayBranchAtCurrentTime(seamlessFromPrevious: false);
            double bufferSeconds = Math.Clamp(MicroblocksQolUtilsModule.Settings.DeathReplayBufferSeconds, 10, 60);
            deathReplayClipStartSeconds = Math.Max(0, deathReplay.TimelineTimeSeconds - bufferSeconds);
            deathReplayDeathRoom = (self.Scene as Level)?.Session.Level ?? recordingRoomName ?? "room";
            deathReplayPauseSuspended = false;
        }

        if (current is null || pendingRecordingStop is not null) return body;
        RecordingDeathAction action = SessionState.Die();
        if (action is RecordingDeathAction.Save or RecordingDeathAction.Discard) {
            RequestStop(self.Scene as Level, save: action == RecordingDeathAction.Save);
            return body;
        }
        // Continuing a failed golden attempt is intentionally uncut: keep the death
        // and respawn, and stay latched even after the berry leaves the followers.
        if (action == RecordingDeathAction.Continue || MicroblocksQolUtilsModule.Settings.RecordingKeepFailedAttempts) {
            RecordingTransitionAutoSave.Reset();
            return body;
        }
        // Retain the old prefix until the actual load succeeds. Normal respawn
        // fallback resolves this pending cut when its playable branch starts.
        pendingDeathBranch = true;
        resumeFromSavedState = false;
        branchActive = false;
        branchSeamlessFromPrevious = false;
        waitingForStablePlayer = true;
        pauseSuspended = false;
        return body;
    }

    private static void LevelTransitionTo(
        On.Celeste.Level.orig_TransitionTo orig,
        Level self,
        LevelData next,
        Vector2 direction
    ) {
        orig(self, next, direction);
        if (current is not null) {
            transitioningRoom = true;
            RecordingTransitionAutoSave.Queue(self, next.Name);
        }
    }

    private static void StrawberryOnCollect(On.Celeste.Strawberry.orig_OnCollect orig, Strawberry self) {
        bool golden = self.Golden && self.Follower.Leader is not null;
        Level? level = self.Scene as Level;
        orig(self);
        if (golden && level is not null && SessionState.CollectGolden()) RequestStop(level, save: true);
    }

    private static ScreenWipe CompleteArea(On.Celeste.Level.orig_CompleteArea_bool_bool_bool orig,
        Level self, bool spotlightWipe, bool skipScreenWipe, bool skipCompleteScreen) {
        // RegisterAreaComplete can bank collectibles before the chapter ends.
        // Latch completion here, but keep the active session/branch through the
        // in-level epilogue and wipe. LevelEnd saves the entire timeline once.
        SessionState.CompleteChapter();
        return orig(self, spotlightWipe, skipScreenWipe, skipCompleteScreen);
    }

    private static void LevelExitStarted(Level level, LevelExit exit, LevelExit.Mode mode,
        Session session, HiresSnow snow) {
        // Golden deaths rebuild the entire Level, unlike ordinary room respawns.
        // Carry only the explicitly continued recording through that exact exit.
        continuingGoldenExit = mode == LevelExit.Mode.GoldenBerryRestart
            && SessionState.ContinuingAfterDeath ? exit : null;
    }

    private static void LevelEnd(
        Level level,
        Scene nextScene,
        ref bool shouldReloadPortraits,
        ref bool shouldDissociateEntities
    ) {
        if (current is not null && ReferenceEquals(nextScene, continuingGoldenExit)) {
            continuingGoldenExit = null;
            RecordingTransitionAutoSave.Reset();
            FinalizeDeathReplayCapture();
            respawnAnchor = null;
            observedRespawnPoint = null;
            transitioningRoom = false;
            return;
        }
        // Some modded exits bypass CompleteArea; do not lose an already completed run.
        if (current is not null && (SessionState.ChapterCompleted || level.Completed))
            RequestStop(level, save: true);
        FlushPendingRecordingStop();
        _ = nextScene;
        _ = shouldReloadPortraits;
        _ = shouldDissociateEntities;
        if (current is not null || deathReplayCurrent is not null || runKey.Length > 0) {
            // Every other exit (save & quit, overworld, PICO8, mod teleports, a crashed
            // level) closes the capture and keeps its source + manifest for a later
            // export from the recording library. Death replays are still discarded.
            SealPendingAndReset();
        }
    }

    private static void SealPendingAndReset() {
        if (current is not null) SealCurrentPending();
        StopAndReset(deleteSource: true);
    }

    private static void GameExiting() => SealCapturesForExit(stopSession: false);

    private static void CriticalErrorDetected(global::Celeste.Mod.UI.CriticalErrorHandler handler) =>
        SealCapturesForExit(stopSession: true);

    private static void SealCapturesForExit(bool stopSession) {
        if (current is null && deathReplayCurrent is null) return;
        // Window close, quit or the in-game crash handler: finalize the active capture
        // (mkv trailer + event footers) within a bounded wait and keep it pending.
        WaitBounded(SealCurrentPending(), 2);
        // The crash overlay keeps the process alive and must not restart a second capture.
        if (stopSession) SessionState.Stop();
        DiscardActiveDeathReplay();
    }

    /// <summary>Death replays are never kept for recovery; their source is dropped.</summary>
    private static void DiscardActiveDeathReplay() {
        if (deathReplayCurrent is not { } death) return;
        deathReplayCurrent = null;
        WaitBounded(death.StopAsync(), 1);
        RecordingPending.Delete(death.Path);
    }

    private static void WaitBounded(Task? task, double seconds) {
        if (task is null) return;
        try {
            task.Wait(TimeSpan.FromSeconds(seconds));
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder");
        }
    }

    /// <summary>Stop the active full recording and keep its source as a pending export.</summary>
    private static Task? SealCurrentPending() {
        NativeRoomRecording? recording = current;
        if (recording is null) return null;
        ResolvePendingDeathBranch();
        if (SealRecordingManifest(recording, CaptureCurrentClips(recording)) is null) {
            DiscardCurrentRecording();
            return null;
        }
        current = null;
        branchActive = false;
        Task stop = recording.StopAsync();
        ObserveStopFailure(stop);
        // The manifest becomes visible to the pending scan once the drain releases it;
        // enforce the un-exported limit then.
        _ = stop.ContinueWith(_ => CleanupRecordings(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
        ResetFullRecordingState();
        return stop;
    }

    private static SealedPendingPlan? SealRecordingManifest(
        NativeRoomRecording recording,
        List<RecordingClip> clips
    ) {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        bool unedited = !settings.RecordingEditingEnabled;
        if (unedited) {
            clips = recording.TimelineTimeSeconds > 0
                ? [new(recording.Path, 0, recording.TimelineTimeSeconds, "", 0, BgmFollowsVideo: true)]
                : [];
        }
        if (clips.Count == 0) return null;
        bool reconstructJob = !unedited && reconstructBgm;
        bool freezeJob = !unedited && settings.RecordingRemoveFreezeFrames;
        RecordingExportOptions options = RecordingExportOptions.FromSettings();
        string output = RecordingPending.OutputFor(recording.Path) ?? NewRecordingOutput(SessionState.Automatic);
        // Seal before stopping: even if the export (or this stop) crashes, the
        // manifest already holds the complete timeline for a retry from the library.
        RecordingPending.Seal(recording.Path, clips, output, unedited, reconstructJob, freezeJob, options);
        return new SealedPendingPlan(clips, output, unedited, reconstructJob, freezeJob, options);
    }

    private static void ObserveStopFailure(Task stop) {
        _ = stop.ContinueWith(
            task => Logger.LogDetailed(task.Exception!, "MicroblocksQolUtils/Recorder"),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default
        );
    }

    private static void BeginRun(Level level) {
        SessionState.ResetRun(keepManualRequest: true);
        PlayerLifecycle.ResetRun();
        runKey = RunKey(level);
        areaSid = level.Session.Area.SID;
        observedRespawnPoint = level.Session.RespawnPoint;
        respawnAnchor = null;
        ActivePrefix.Clear();
        branchActive = false;
        branchSeamlessFromPrevious = false;
        waitingForStablePlayer = false;
        pauseSuspended = false;
        pauseResumeAfterMediaSeconds = null;
        transitioningRoom = false;
        ResetDeathReplayState(waitForStablePlayer: false);
        fullRecordingEnabled = false;
        // The selected mode is run-wide; rhythm exceptions are attached to individual clips.
        reconstructBgm = MicroblocksQolUtilsModule.Settings.BgmMode == BgmRecordingMode.SfxOnlyWithPostMix;
        recordingRoomName = null;
    }

    private static void StartRunRecording(Level level) {
        string tempRoot = Path.Combine(ResolveRecordingRoot(), ".working", Sanitize(runKey));
        Directory.CreateDirectory(tempRoot);
        string path = Path.Combine(tempRoot, $"full-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.mkv");
        current = NativeRoomRecording.Start(path);
        if (current is null) return;
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        SessionState.Start(SessionState.Next(CarriesGolden(level.Tracker.GetEntity<Player>()) || HasUncollectedGolden(level)),
            settings.GoldenRecordingEnd, settings.GoldenRecordingDeath);
        // The manifest exists from the first frame, so even a crash within a second of
        // starting leaves an identifiable source under .working.
        RecordingPending.Register(path, NewRecordingManifest());
        ActivePrefix.Clear();
        respawnAnchor = null;
        observedRespawnPoint = level.Session.RespawnPoint;
        StartBranchAtCurrentTime();
        RecordingTransitionAutoSave.Queue(level, level.Session.Level);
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

    private static RecordingManifest NewRecordingManifest() {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        return new RecordingManifest {
            Version = 2,
            Kind = SessionState.Automatic ? "auto" : "full",
            Output = NewRecordingOutput(SessionState.Automatic),
            CreatedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Seconds = 0,
            FrameRate = settings.RecordingFrameRate,
            BitrateKbps = settings.RecordingBitrateKbps,
            Encoder = settings.RecordingEncoder,
            BgmEventMapFile = settings.BgmEventMapFile
        };
    }

    private static string NewRecordingOutput(bool automatic) => Path.Combine(
        automatic ? AutoRecordingRoot : FullRecordingRoot,
        Sanitize(areaSid),
        $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Sanitize(areaSid)}-{Guid.NewGuid():N}.mp4"
    );

    /// <summary>Export a recording kept under .working (clean stop or crash recovery).</summary>
    public static bool ExportPending(string source, out string error) {
        error = "";
        string root = ResolveRecordingRoot();
        if (!RecordingPending.TryGet(root, source, out RecordingManifest? manifest) || manifest is null) {
            error = "未找到待导出的录像";
            return false;
        }
        if (RecordingPending.IsActive(source)) {
            error = "录像仍在录制或收尾中";
            return false;
        }
        string output = manifest.Output;
        if (output.Length == 0) {
            error = "录像缺少输出位置";
            return false;
        }
        if (TryGetFinalizationProgress(output, out _, out _)) {
            error = "录像正在导出中";
            return false;
        }
        List<RecordingClip> clips = manifest.Clips is { Length: > 0 } sealedClips
            ? [.. sealedClips]
            : manifest.Seconds > 0
                ? [new RecordingClip(source, 0, manifest.Seconds, "", 0, BgmFollowsVideo: true)]
                : [];
        if (clips.Count == 0 || clips.Any(clip => !File.Exists(clip.Source))) {
            error = "录像源文件不完整";
            return false;
        }
        // A crash-interrupted recording has no edit timeline: it exports as a full-range copy.
        bool unedited = manifest.Unedited || manifest.Clips is not { Length: > 0 };
        RecordingFinalizationJob job = new(
            clips,
            output,
            manifest.Automatic ? "自动录像" : "手动录像",
            manifest.ReconstructBgm,
            manifest.RemoveFreezeFrames,
            PreferVideoCopy: unedited,
            RecordedAtUnixMs: manifest.CreatedAtUnixMs
        );
        long finalizationId = BeginFinalization([job]);
        Interlocked.Increment(ref finalizingCount);
        // A pending export already produced its MP4 even if gameplay SFX were missing;
        // treating that as success is what lets the user clear the pending item.
        _ = FinishStoppedRecordingAsync(Task.CompletedTask, RecordingPending.SourceFiles(source),
            [job], finalizationId, manifest.ExportOptions(), keepSourcesWhenSfxMissing: false);
        return true;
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

    private static List<RecordingClip> CaptureCurrentClips(NativeRoomRecording recording) {
        List<RecordingClip> clips = [.. ActivePrefix];
        RecordingClip? currentClip = CurrentClip(recording.TimelineTimeSeconds);
        if (currentClip is not null) clips.Add(currentClip);
        return clips;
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

    private static void FinalizeDeathReplayCapture() {
        NativeRoomRecording? recording = deathReplayCurrent;
        if (recording is not null) QueueDeathReplay(recording);
        deathReplayCurrent = null;
        if (recording is not null) {
            FinishStoppedRecording(recording, recording.StopAsync(), TakeDeathReplayJobs());
        }
        ResetDeathReplayState(waitForStablePlayer: true);
    }

    private static bool CarriesGolden(Player? player) => player?.Leader.Followers
        .Any(follower => follower.Entity is Strawberry { Golden: true }) == true;

    private static bool HasUncollectedGolden(Level level) {
        if (level.Session.MapData is not MapData map) return false;
        return MapCollectibleCache.Get(map).Any(collectible =>
            collectible.Kind == MiniMapCollectibleKind.GoldenBerry
            && string.Equals(collectible.Room, level.Session.Level, StringComparison.Ordinal)
            && !collectible.IsCollected(level.Session));
    }

    private static bool PauseOverlayCleared(Level level) {
        return !level.Paused
            && QolSettingsOverlay.ActivePage is null
            && level.Entities.FindFirst<TextMenu>() is null
            && level.Entities.FindFirst<MaterialModOptions>() is null;
    }

    private static void ObserveRoom(Level level) {
        string room = level.Session.Level;
        // A session flag can change inside the same room, so only skip when nothing did.
        bool rhythmSensitive = RhythmMapDetector.IsRhythmSensitive(level, room);
        if (recordingRoomName == room && recordingRoomRhythmSensitive == rhythmSensitive) return;
        // Close with the OLD room's metadata before selecting the new policy. This also
        // handles teleports and restored saves, not just normal TransitionTo calls.
        NativeRoomRecording? full = current;
        NativeRoomRecording? death = deathReplayCurrent;
        double fullTime = full?.TimelineTimeSeconds ?? 0;
        double deathTime = death?.TimelineTimeSeconds ?? 0;
        if (branchActive && CurrentClip(fullTime, minimumDuration: 0) is { } fullClip) ActivePrefix.Add(fullClip);
        if (deathReplayBranchActive && CurrentDeathReplayClip(deathTime, minimumDuration: 0) is { } deathClip)
            DeathReplayPrefix.Add(deathClip);

        recordingRoomName = room;
        // A rhythm room is the only room whose music must keep the captured phase.
        recordingRoomRhythmSensitive = rhythmSensitive;
        if (branchActive) {
            branchStartSeconds = fullTime;
            branchMusicStart = MusicPosition.Read();
            branchSeamlessFromPrevious = true;
            branchRoomName = room;
            branchRhythmSensitive = recordingRoomRhythmSensitive;
        }
        if (deathReplayBranchActive) {
            deathReplayBranchStartSeconds = deathTime;
            deathReplayMusicStart = MusicPosition.Read();
            deathReplayBranchSeamlessFromPrevious = true;
            deathReplayBranchRoomName = room;
            deathReplayBranchRhythmSensitive = recordingRoomRhythmSensitive;
        }
        if (reconstructBgm && recordingRoomRhythmSensitive)
            Logger.Log(LogLevel.Info, "MicroblocksQolUtils/Recorder",
                $"Rhythm-sensitive room '{room}': only this room's clips keep captured music synchronized with video.");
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

    private static void DiscardDeathReplayRecording() {
        NativeRoomRecording? recording = deathReplayCurrent;
        deathReplayCurrent = null;
        if (recording is not null) FinishStoppedRecording(recording, recording.StopAsync(), []);
        PendingDeathReplays.Clear();
        ResetDeathReplayState(waitForStablePlayer: false);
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

    private static void FinishStoppedRecording(
        NativeRoomRecording recording,
        Task stop,
        IReadOnlyList<RecordingFinalizationJob> jobs,
        RecordingExportOptions? options = null,
        bool keepSourcesWhenSfxMissing = true
    ) {
        string[] temporaryFiles = RecordingPending.SourceFiles(recording.Path);
        if (jobs.Count == 0) {
            // Explicit discard: drop the manifest before the capture drains so no
            // pending row can appear for a recording the user threw away.
            RecordingPending.Discard(recording.Path);
            ObserveStopFailure(stop);
            _ = stop.ContinueWith(_ => DeleteTemporaryFiles(temporaryFiles), TaskScheduler.Default);
            return;
        }

        long finalizationId = BeginFinalization(jobs);
        Interlocked.Increment(ref finalizingCount);
        _ = FinishStoppedRecordingAsync(stop, temporaryFiles, jobs, finalizationId, options, keepSourcesWhenSfxMissing);
    }

    private static async Task FinishStoppedRecordingAsync(
        Task stop,
        IReadOnlyCollection<string> temporaryFiles,
        IReadOnlyList<RecordingFinalizationJob> jobs,
        long finalizationId,
        RecordingExportOptions? options = null,
        bool keepSourcesWhenSfxMissing = true
    ) {
        bool completed = true;
        try {
            await stop.ConfigureAwait(false);
            options ??= RecordingExportOptions.FromSettings();
            double totalWeight = jobs.Sum(job => job.Weight);
            double completedWeight = 0d;
            foreach (RecordingFinalizationJob job in jobs) {
                double capturedCompletedWeight = completedWeight;
                bool finished = await NativeRecordingFinalizer.FinishAsync(
                    job.Clips,
                    job.Output,
                    job.Description,
                    job.ReconstructBgm,
                    job.RemoveFreezeFrames,
                    progress => UpdateFinalization(
                        finalizationId,
                        job.Output,
                        (capturedCompletedWeight + job.Weight * progress) / totalWeight,
                        progress,
                        job.Description
                    ),
                    preferVideoCopy: job.PreferVideoCopy,
                    options: options
                ).ConfigureAwait(false);
                if (!finished) {
                    completed = false;
                    RecordingLibrary.DeleteFinalizerArtifacts(job.Output);
                } else {
                    if (job.RecordedAtUnixMs > 0) PreserveRecordedTime(job);
                    if (NativeCaptureBridge.LastFinalizeMissingSfx) {
                        if (keepSourcesWhenSfxMissing) {
                            // Keep the source mkv and the event journals: an export without a
                            // gameplay SFX track can only be repaired from them.
                            completed = false;
                            string source = job.Clips.Count > 0 ? job.Clips[0].Source : "";
                            if (source.Length > 0 && File.Exists(RecordingPending.ManifestPath(source))) {
                                DeleteIncompleteExport(job.Output);
                                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder",
                                    $"Export {Path.GetFileName(job.Output)} has no SFX track; removed the incomplete export and kept the recording sources for a re-render");
                            } else {
                                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder",
                                    $"Export {Path.GetFileName(job.Output)} has no SFX track; keeping the recording sources for a re-render");
                            }
                        } else {
                            Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder",
                                $"Export {Path.GetFileName(job.Output)} has no SFX track; the pending source was released anyway");
                        }
                    }
                }
                lock (FinalizationProgressLock) {
                    string path = Path.GetFullPath(job.Output);
                    if (ActiveFinalizationOutputs.TryGetValue(path, out FinalizationOutputProgressState? state)
                        && state.FinalizationId == finalizationId) ActiveFinalizationOutputs.Remove(path);
                }
                completedWeight += job.Weight;
            }
            if (completed) DeleteTemporaryFiles(temporaryFiles);
            else {
                Logger.Log(
                    LogLevel.Warn,
                    "MicroblocksQolUtils/Recorder",
                    $"Finalization did not produce a complete export; preserved continuous recording files under {Path.GetDirectoryName(temporaryFiles.FirstOrDefault() ?? "")}"
                );
            }
            CleanupRecordings();
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder");
        } finally {
            EndFinalization(finalizationId);
            Interlocked.Decrement(ref finalizingCount);
        }
    }

    private static long BeginFinalization(IReadOnlyList<RecordingFinalizationJob> jobs) {
        long id = Interlocked.Increment(ref nextFinalizationId);
        double weight = jobs.Sum(job => job.Weight);
        lock (FinalizationProgressLock) {
            ActiveFinalizations[id] = new FinalizationProgressState(
                weight,
                0d,
                jobs[0].Description,
                ++finalizationUpdateSequence
            );
            foreach (RecordingFinalizationJob job in jobs) {
                DateTime startedAt = job.RecordedAtUnixMs > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(job.RecordedAtUnixMs).LocalDateTime
                    : DateTime.Now;
                ActiveFinalizationOutputs[Path.GetFullPath(job.Output)] =
                    new FinalizationOutputProgressState(0d, job.Description, id, startedAt);
            }
        }
        return id;
    }

    private static void UpdateFinalization(
        long id,
        string output,
        double progress,
        double outputProgress,
        string description
    ) {
        lock (FinalizationProgressLock) {
            if (!ActiveFinalizations.TryGetValue(id, out FinalizationProgressState? state)) return;
            state.Progress = Math.Clamp(progress, 0d, 1d);
            state.Description = description;
            state.UpdateSequence = ++finalizationUpdateSequence;
            string path = Path.GetFullPath(output);
            if (ActiveFinalizationOutputs.TryGetValue(path, out FinalizationOutputProgressState? outputState)
                && outputState.FinalizationId == id) {
                outputState.Progress = Math.Clamp(outputProgress, 0d, 1d);
                outputState.Description = description;
            }
        }
    }

    private static void PreserveRecordedTime(RecordingFinalizationJob job) {
        try {
            if (!File.Exists(job.Output)) return;
            DateTime utc = DateTimeOffset.FromUnixTimeMilliseconds(job.RecordedAtUnixMs).UtcDateTime;
            File.SetLastWriteTimeUtc(job.Output, utc);
            string timeline = job.Output + ".timeline.json";
            if (File.Exists(timeline)) File.SetLastWriteTimeUtc(timeline, utc);
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder");
        }
    }

    private static void DeleteIncompleteExport(string output) {
        try {
            if (File.Exists(output)) File.Delete(output);
            string timeline = output + ".timeline.json";
            if (File.Exists(timeline)) File.Delete(timeline);
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder");
        }
    }

    private static void EndFinalization(long id) {
        lock (FinalizationProgressLock) {
            ActiveFinalizations.Remove(id);
            foreach (string output in ActiveFinalizationOutputs
                         .Where(pair => pair.Value.FinalizationId == id)
                         .Select(pair => pair.Key)
                         .ToArray()) {
                ActiveFinalizationOutputs.Remove(output);
            }
        }
    }

    /// <summary>Keeps captured sources after export when MQOL_KEEP_SOURCES is set.</summary>
    internal static bool PreserveSources =>
        Environment.GetEnvironmentVariable("MQOL_KEEP_SOURCES") is { Length: > 0 } value
        && value != "0";

    private static void DeleteTemporaryFiles(IEnumerable<string> files) {
        string[] list = files as string[] ?? files.ToArray();
        if (PreserveSources) {
            string[] kept = list.Where(File.Exists).ToArray();
            if (kept.Length > 0)
                Logger.Log(LogLevel.Info, "MicroblocksQolUtils/Recorder",
                    $"MQOL_KEEP_SOURCES: kept {kept.Length} source file(s) under {Path.GetDirectoryName(kept[0])}");
            return;
        }
        foreach (string file in list) {
            try { File.Delete(file); } catch { }
        }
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

    private static int DeleteOldCompletedRecordings(
        string root,
        RecordingLibraryKind kind,
        int retentionCount
    ) {
        if (!Directory.Exists(root)) return 0;
        FileInfo[] completed = Directory
            .EnumerateFiles(root, "*.mp4", SearchOption.AllDirectories)
            .Select(path => new FileInfo(path))
            .Where(file => File.Exists(file.FullName + ".timeline.json")
                && RecordingLibrary.KindOf(root, file.FullName) == kind)
            .OrderByDescending(file => file.LastWriteTimeUtc)
            .ToArray();
        int deleted = 0;
        foreach (FileInfo file in completed.Skip(retentionCount)) {
            try {
                File.Delete(file.FullName);
                try { File.Delete(file.FullName + ".timeline.json"); } catch { }
                deleted++;
            } catch (Exception exception) {
                Logger.Log(
                    LogLevel.Warn,
                    "MicroblocksQolUtils/Recorder/Cleanup",
                    $"Cannot delete old recording {file.FullName}: {exception.Message}"
                );
            }
        }
        return deleted;
    }

    /// <summary>Un-exported sources are full-size capture files: keep them under their own
    /// limit (manual and automatic together), oldest first, and never touch one that is
    /// being exported or belongs to the live capture.</summary>
    private static int DeleteOldPendingRecordings(string root, int retentionCount) {
        if (!Directory.Exists(root)) return 0;
        var pending = RecordingPending.List(root)
            .Where(entry => !TryGetFinalizationProgress(entry.Manifest.Output, out _, out _))
            .OrderByDescending(entry => entry.Manifest.CreatedAtUnixMs)
            .ToArray();
        int deleted = 0;
        foreach (PendingRecording entry in pending.Skip(retentionCount)) {
            try {
                RecordingPending.Delete(entry.Source);
                deleted++;
            } catch (Exception exception) {
                Logger.Log(
                    LogLevel.Warn,
                    "MicroblocksQolUtils/Recorder/Cleanup",
                    $"Cannot delete old pending recording {entry.Source}: {exception.Message}"
                );
            }
        }
        return deleted;
    }

    private static string ResolveRecordingRoot() {
        string configured = Environment.ExpandEnvironmentVariables(MicroblocksQolUtilsModule.Settings.RecordingDirectory.Trim());
        if (configured.Length > 0) return configured;
        string videos = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
        if (videos.Length == 0) videos = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(videos, "Celeste", "microblocks-qol-recordings");
    }

    private static string RunKey(Level level) {
        return $"{level.Session.Area.SID}|{(int)level.Session.Area.Mode}";
    }

    private static bool RespawnPointChanged(Vector2? previous, Vector2? currentPoint) {
        if (previous.HasValue != currentPoint.HasValue) return true;
        return previous.HasValue
            && Vector2.DistanceSquared(previous.Value, currentPoint!.Value) > 0.01f;
    }

    private static string Sanitize(string value) {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(character => invalid.Contains(character) || char.IsWhiteSpace(character) ? '_' : character).ToArray());
    }

    private sealed record PendingRecordingStop(Level? Level, bool Save);

    private sealed record SealedPendingPlan(
        List<RecordingClip> Clips,
        string Output,
        bool Unedited,
        bool ReconstructBgm,
        bool RemoveFreezeFrames,
        RecordingExportOptions Options
    );

    private sealed record PendingDeathReplay(
        IReadOnlyList<RecordingClip> Clips,
        DateTime OccurredAt,
        string AreaSid,
        string Room,
        bool ReconstructBgm,
        bool RemoveFreezeFrames
    );

    private sealed record RecordingFinalizationJob(
        IReadOnlyList<RecordingClip> Clips,
        string Output,
        string Description,
        bool ReconstructBgm,
        bool RemoveFreezeFrames,
        bool PreferVideoCopy = false,
        long RecordedAtUnixMs = 0
    ) {
        public double Weight => Math.Max(0.1d, Clips.Sum(clip => clip.DurationSeconds));
    }

    private sealed class FinalizationProgressState(
        double weight,
        double progress,
        string description,
        long updateSequence
    ) {
        public double Weight { get; } = weight;
        public double Progress { get; set; } = progress;
        public string Description { get; set; } = description;
        public long UpdateSequence { get; set; } = updateSequence;
    }

    private sealed class FinalizationOutputProgressState(
        double progress,
        string description,
        long finalizationId,
        DateTime startedAt
    ) {
        public DateTime StartedAt { get; } = startedAt;
        public double Progress { get; set; } = progress;
        public string Description { get; set; } = description;
        public long FinalizationId { get; } = finalizationId;
    }
}
