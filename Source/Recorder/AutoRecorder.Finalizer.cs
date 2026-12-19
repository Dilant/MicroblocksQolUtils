namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {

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

    private static string Sanitize(string value) {
        char[] invalid = Path.GetInvalidFileNameChars();
        return new string(value.Select(character => invalid.Contains(character) || char.IsWhiteSpace(character) ? '_' : character).ToArray());
    }
}
