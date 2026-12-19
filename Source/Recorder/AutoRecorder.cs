using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {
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

    private static bool RespawnPointChanged(Vector2? previous, Vector2? currentPoint) {
        if (previous.HasValue != currentPoint.HasValue) return true;
        return previous.HasValue
            && Vector2.DistanceSquared(previous.Value, currentPoint!.Value) > 0.01f;
    }
}
