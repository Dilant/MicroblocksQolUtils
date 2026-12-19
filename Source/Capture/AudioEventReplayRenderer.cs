namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Replays the SFX journal through an independent FMOD Studio system.
/// The live Celeste system is never switched to an NRT output and is never used for replay.</summary>
internal static partial class AudioEventReplayRenderer {
    private const int SampleRate = 48_000;
    private const int Channels = 2;
    private const int MaxRenderTailSeconds = 2;
    private static readonly object RenderGate = new();
    /// <summary>Learned loop boundary of one streamed event: its timeline may wrap before
    /// the event length reported by FMOD.</summary>
    private sealed class LoopState {
        internal int LastTimelineMs = -1;
        internal int LoopEndMs;
        internal void Reset() => LastTimelineMs = -1;
    }

    private sealed record ReplayVoice(FMOD.Studio.EventInstance Instance, bool FinishNaturally,
        bool Stream, bool Primed = false, bool Opaque = false, long UnreadySinceMs = -1,
        string Path = "", int LengthMs = 0, LoopState? Loop = null);

    internal static bool RenderToSidecar(string journalPath, string sidecarPath, double durationSeconds) {
        AudioEventSource source = AudioEventSource.Read(journalPath);
        return RenderToSidecar(source, sidecarPath, durationSeconds, null);
    }

    internal static bool RenderToSidecar(string journalPath, string sidecarPath,
        IReadOnlyList<RecordingClip> clips, Action<double>? progress = null) {
        AudioEventSource source = AudioEventSource.Read(journalPath);
        IReadOnlyList<AudioCommand> planned = PlanSfxCommands(source, clips);
        ReportStartBreakdown(source.Commands, planned);
        return RenderToSidecar(new AudioEventSource(0, planned),
            sidecarPath, clips.Sum(c => c.DurationSeconds), clips, progress: progress);
    }

    /// <summary>Per-event start counts decide whether a "silent event" report means the
    /// capture never saw it or the retained clips cut it out.</summary>
    private static void ReportStartBreakdown(IReadOnlyList<AudioCommand> journal,
        IReadOnlyList<AudioCommand> planned) {
        static string Breakdown(IReadOnlyList<AudioCommand> commands) {
            Dictionary<string, int> counts = new(StringComparer.Ordinal);
            int dashes = 0, total = 0;
            foreach (AudioCommand command in commands) {
                if (command.Operation != "start") continue;
                total++;
                if (command.EventPath.Contains("dash_", StringComparison.Ordinal)) dashes++;
                counts[command.EventPath] = counts.GetValueOrDefault(command.EventPath) + 1;
            }
            string top = string.Join(", ", counts.OrderByDescending(pair => pair.Value).Take(5)
                .Select(pair => $"{Path.GetFileName(pair.Key)}={pair.Value}"));
            return $"{total} starts (dash={dashes}{(top.Length == 0 ? "" : ", " + top)})";
        }
        int journalDashes = journal.Count(command => command.Operation == "start"
            && command.EventPath.Contains("dash_", StringComparison.Ordinal));
        int plannedDashes = planned.Count(command => command.Operation == "start"
            && command.EventPath.Contains("dash_", StringComparison.Ordinal));
        Logger.Log(LogLevel.Info, "MicroblocksQolUtils/Recorder/OfflineAudio",
            $"SFX journal {Breakdown(journal)} -> planned {Breakdown(planned)}");
        if (journalDashes > 0 && plannedDashes == 0)
            Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
                $"SFX journal holds {journalDashes} dash start(s) but none fall inside the retained clips; "
                + "dash sounds will be missing from the export");
    }

    internal static bool RenderCommandsToSidecar(IReadOnlyList<AudioCommand> commands,
        string sidecarPath, double durationSeconds, Action<double>? progress = null) =>
        RenderToSidecar(new AudioEventSource(0, commands), sidecarPath, durationSeconds, null, 3, progress);

    private static bool RenderToSidecar(AudioEventSource source, string sidecarPath,
        double durationSeconds, IReadOnlyList<RecordingClip>? clips, ushort busId = 1,
        Action<double>? progress = null) {
        if (durationSeconds <= 0) return false;
        lock (RenderGate) {
            FMOD.Studio.System? studio = null;
            bool previousSuppress = AudioEventCapture.Suppress;
            AudioEventCapture.Suppress = true;
            try {
                Check(FMOD.Studio.System.create(out studio), "create offline Studio system");
                Check(studio.getLowLevelSystem(out FMOD.System lowLevel), "get offline low-level system");
                Check(lowLevel.setSoftwareFormat(SampleRate, FMOD.SPEAKERMODE.STEREO, 0), "set offline format");
                Check(lowLevel.setOutput(FMOD.OUTPUTTYPE.NOSOUND_NRT), "set offline NRT output");
                // Best effort: a larger buffer absorbs decoder hiccups. Report whether it
                // was accepted: the whole "buffer covers the speed" claim depends on it.
                FMOD.RESULT streamBufferResult =
                    lowLevel.setStreamBufferSize(StreamBufferBytes, FMOD.TIMEUNIT.RAWBYTES);
                // Studio delays stream starts by 8192 samples (171ms) to hide buffering.
                // PrimeStreams buffers in real time instead, so that gap would only be
                // recorded silence, e.g. at every clip that resumes mid-song.
                Check(studio.getAdvancedSettings(out FMOD.Studio.ADVANCEDSETTINGS advanced), "get offline Studio settings");
                advanced.streamingscheduledelay = 1;
                Check(studio.setAdvancedSettings(advanced), "set offline Studio settings");
                Check(studio.initialize(1024, FMOD.Studio.INITFLAGS.SYNCHRONOUS_UPDATE,
                    FMOD.INITFLAGS.STREAM_FROM_UPDATE, IntPtr.Zero), "initialize offline Studio system");
                Dictionary<string, Guid> eventIds = LoadBanks(studio, source.Commands);

                using MixerCapture capture = new(sidecarPath, clips, busId);
                bool isMusicBus = busId == 3;
                string label = isMusicBus ? "music" : "SFX";
                Check(lowLevel.getMasterChannelGroup(out FMOD.ChannelGroup master), "get offline master group");
                capture.Attach(lowLevel, master);
                Dictionary<ulong, ReplayVoice> instances = [];
                IReadOnlyList<AudioCommand> commands = source.Commands;
                double elapsed = 0;
                lowLevel.getDSPBufferSize(out uint blockSamples, out _);
                double blockSeconds = blockSamples > 0 ? blockSamples / (double)SampleRate : 512d / SampleRate;
                double end = durationSeconds + (clips is null ? MaxRenderTailSeconds : 0);
                int index = 0;
                int seeksHandled = 0;
                long primeWaitMs = 0;
                long periodicWaitMs = 0;
                double lastStreamPause = 0;
                double slowStartAt = 0, slowStartUntil = 0, slowStartWall = 0;
                var wall = System.Diagnostics.Stopwatch.StartNew();
                double reportedProgress = -1d;
                StreamWatch watch = new();
                while (elapsed < end) {
                    while (index < commands.Count
                        && RelativeSeconds(source, commands[index].TimestampNanos) <= elapsed + 1e-9) {
                        Apply(commands[index++], studio, instances, eventIds, watch);
                    }
                    bool pause = false, periodic = false, seekPause = false;
                    int pauseMs = 0;
                    if (watch.Seeks != seeksHandled) {
                        seeksHandled = watch.Seeks;
                        pause = true; pauseMs = StreamPauseWaitMilliseconds; watch.SeekPrimes++;
                        seekPause = true;
                    } else if (watch.LoopNear) {
                        pause = true; pauseMs = StreamPauseWaitMilliseconds; watch.LoopPrimes++;
                    } else if (elapsed - lastStreamPause >= PeriodicStreamPrimeIntervalSeconds
                        && HasPlayingStream(instances)) {
                        pause = true; periodic = true;
                        pauseMs = isMusicBus
                            ? MusicPeriodicStreamPrimeWaitMilliseconds
                            : SfxPeriodicStreamPrimeWaitMilliseconds;
                        watch.PeriodicPrimes++;
                    }
                    if (pause) {
                        // A seek needs the studio pumped, not just a sleep: FMOD reports the
                        // stream PLAYING again right after setTimelinePosition, so nothing
                        // else waits for the data to be decoded from the new position.
                        long wait = seekPause
                            ? PumpForStreamData(studio, master, capture, pauseMs)
                            : PauseForStreamData(pauseMs);
                        if (periodic) periodicWaitMs += wait; else primeWaitMs += wait;
                        lastStreamPause = elapsed;
                    }
                    long primeBudget = MaxStreamPrimeTotalMilliseconds - primeWaitMs;
                    if (primeBudget > 0) {
                        primeWaitMs += PrimeStreams(studio, master, capture, instances,
                            Math.Min(MaxStreamPrimeMilliseconds, primeBudget), watch,
                            wall.ElapsedMilliseconds);
                    } else if (!watch.BudgetExhausted) {
                        // Past the budget a starving stream renders without waiting, which
                        // is exactly the defect this render was supposed to avoid.
                        watch.BudgetExhausted = true;
                        Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
                            $"Offline {label} stream prime budget spent ({primeWaitMs}ms); later starts "
                            + "and seeks render without waiting and can be silent");
                    }
                    if (watch.NewStream) {
                        watch.NewStream = false;
                        if (!isMusicBus) {
                            slowStartAt = elapsed;
                            slowStartUntil = elapsed + StreamStartSlowSeconds;
                            slowStartWall = wall.Elapsed.TotalSeconds;
                        }
                        lastStreamPause = elapsed;
                    }
                    capture.SetTime(elapsed);
                    Check(studio.update(), "offline Studio update");
                    capture.ThrowIfFailed();
                    foreach (var (id, voice) in instances.ToArray()) {
                        if (!voice.Instance.isValid()) { instances.Remove(id); continue; }
                        if (voice.Instance.getPlaybackState(out var state) == FMOD.RESULT.OK
                            && state == FMOD.Studio.PLAYBACK_STATE.STOPPED) {
                            _ = voice.Instance.release();
                            instances.Remove(id);
                        }
                    }
                    ObserveStreams(instances, watch);
                    elapsed = Math.Max(elapsed + blockSeconds, capture.TimeSeconds);
                    if (progress is not null) {
                        double value = Math.Clamp(elapsed / end, 0d, 1d);
                        if (value - reportedProgress >= 0.005d || value >= 1d) {
                            reportedProgress = value;
                            progress(value);
                        }
                    }
                    if (elapsed < slowStartUntil && HasPlayingStream(instances)) {
                        double target = slowStartWall + (elapsed - slowStartAt);
                        double ahead = target - wall.Elapsed.TotalSeconds;
                        if (ahead > 0) Thread.Sleep(TimeSpan.FromSeconds(Math.Min(ahead, 0.05)));
                    }
                }
                foreach (var voice in instances.Values) {
                    var instance = voice.Instance;
                    if (instance.isValid()) _ = instance.stop(FMOD.Studio.STOP_MODE.IMMEDIATE);
                    if (instance.isValid()) _ = instance.release();
                }
                Check(studio.flushCommands(), "flush offline Studio commands");
                capture.Detach(master);
                // Audio that renders as digital silence is indistinguishable from a
                // recording whose journal never captured a start. Report both numbers so
                // a "missing dash" report can be told apart from a broken replay.
                int starts = commands.Count(command => command.Operation == "start");
                Logger.Log(LogLevel.Info, "MicroblocksQolUtils/Recorder/OfflineAudio",
                    $"Offline {label} render: {commands.Count} commands ({starts} starts), "
                    + $"{capture.WrittenFrames} frames, peak {capture.Peak:F5}, "
                    + $"{wall.Elapsed.TotalSeconds:F1}s wall, prime {primeWaitMs}ms, periodic {periodicWaitMs}ms, "
                    + $"starving {watch.StarvingBlocks} block(s) "
                    + $"({watch.StarvingWhilePrimedBlocks} already primed), "
                    + $"{watch.Seeks} stream seek(s), {watch.OpaqueStreams} unobservable stream(s), "
                    + $"{watch.LoopPrimes} loop prime(s), {watch.SeekPrimes} seek prime(s), "
                    + $"{watch.PeriodicPrimes} periodic prime(s), stream buffer {streamBufferResult}");
                if (watch.StarvingBlocks > 0)
                    Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
                        $"Offline {label} mixed {watch.StarvingBlocks} block(s) while a streamed event "
                        + "was starving; those stretches are silent or clipped in the export");
                if (!isMusicBus && (starts == 0 || capture.Peak <= 1e-4f))
                    Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
                        $"Offline {label} track is silent ({starts} starts, peak {capture.Peak:F5}); "
                        + "the exported video will play without gameplay sound effects");
                return capture.WrittenFrames > 0;
            } catch (Exception exception) {
                Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/OfflineSfx");
                return false;
            } finally {
                AudioEventCapture.Suppress = previousSuppress;
                try { if (studio is not null && studio.isValid()) _ = studio.release(); } catch { }
            }
        }
    }

    internal static IReadOnlyList<AudioCommand> PlanSfxCommands(AudioEventSource source,
        IReadOnlyList<RecordingClip> clips) {
        // Replay on the OUTPUT clock. Discarded time must neither start sounds nor
        // consume the remaining duration of a retained one-shot.
        Dictionary<ulong, ulong> included = [];
        ulong nextId = 0;
        double output = 0;
        RecordingClip? previous = null;
        List<AudioCommand> result = [];
        foreach (RecordingClip clip in clips) {
            ulong At(double time) => (ulong)Math.Round(Math.Max(0, time) * 1_000_000_000d);
            bool cut = previous is not null && (previous.Source != clip.Source
                || Math.Abs(previous.StartSeconds + previous.DurationSeconds - clip.StartSeconds) > 1e-7);
            if (cut) {
                result.Add(new(At(output), 0, "", "cut"));
                // The old voices can finish, but commands in a new branch must
                // not modify them, even if a native handle is reused.
                included.Clear();
            }
            AudioCommand? listener = source.Commands.LastOrDefault(command => command.Operation == "listener"
                && RelativeSeconds(source, command.TimestampNanos) <= clip.StartSeconds);
            if (listener is not null) result.Add(listener with { TimestampNanos = At(output) });
            foreach (AudioCommand command in source.Commands) {
                double time = RelativeSeconds(source, command.TimestampNanos);
                if (time < clip.StartSeconds || time >= clip.StartSeconds + clip.DurationSeconds) continue;
                ulong timestamp = At(output + time - clip.StartSeconds);
                if (command.Operation == "listener") {
                    result.Add(command with { TimestampNanos = timestamp });
                    continue;
                }
                if (command.Operation == "start") {
                    if (included.TryGetValue(command.InstanceId, out ulong oldId))
                        result.Add(command with { TimestampNanos = timestamp, InstanceId = oldId, Operation = "stop" });
                    included[command.InstanceId] = ++nextId;
                }
                if (included.TryGetValue(command.InstanceId, out ulong id))
                    result.Add(command with { TimestampNanos = timestamp, InstanceId = id });
            }
            output += clip.DurationSeconds;
            previous = clip;
        }
        return result.OrderBy(command => command.TimestampNanos).ToArray();
    }

    private static double RelativeSeconds(AudioEventSource source, ulong timestamp) =>
        timestamp <= source.OriginNanos ? 0d : (timestamp - source.OriginNanos) / 1_000_000_000d;

    private static void Apply(AudioCommand command, FMOD.Studio.System studio,
        Dictionary<ulong, ReplayVoice> instances, IReadOnlyDictionary<string, Guid> eventIds,
        StreamWatch watch) {
        if (command.Operation == "cut") {
            foreach (var (id, voice) in instances.ToArray()) {
                if (voice.FinishNaturally) continue;
                if (voice.Instance.isValid()) {
                    _ = voice.Instance.stop(FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
                    _ = voice.Instance.release();
                }
                instances.Remove(id);
            }
            watch.LoopNear = false;
            return;
        }
        if (command.Operation == "listener") {
            if (Unpack(command.Attributes) is { } listener) _ = studio.setListenerAttributes((int)command.Value.GetValueOrDefault(), listener);
            return;
        }
        if (AudioEventPaths.IsMusic(command.EventPath)
            && !string.Equals(command.Bus, "music", StringComparison.OrdinalIgnoreCase)) return;
        if (command.Operation == "start") {
            FMOD.Studio.EventInstance instance;
            bool finishNaturally, stream;
            int lengthMs = 0;
            if (!instances.TryGetValue(command.InstanceId, out var existing) || !existing.Instance.isValid()) {
                FMOD.Studio.EventDescription description;
                FMOD.RESULT resolved = eventIds.TryGetValue(command.EventPath, out Guid id)
                    || (command.EventPath.StartsWith("guid://", StringComparison.OrdinalIgnoreCase)
                        && Guid.TryParse(command.EventPath.AsSpan(7), out id))
                    ? studio.getEventByID(id, out description)
                    : studio.getEvent(command.EventPath, out description);
                if (resolved != FMOD.RESULT.OK && AudioEventPaths.IsSnapshot(command.EventPath)) {
                    // Missing snapshot state is optional; never fail the export over it.
                    Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
                        $"Skipping unavailable snapshot {command.EventPath}");
                    return;
                }
                Check(resolved, $"resolve replay event {command.EventPath}");
                Check(description.createInstance(out instance), $"create replay event {command.EventPath}");
                finishNaturally = !string.Equals(command.Bus, "music", StringComparison.OrdinalIgnoreCase)
                    && description.isOneshot(out bool oneShot) == FMOD.RESULT.OK && oneShot;
                stream = description.isStream(out bool isStream) == FMOD.RESULT.OK && isStream;
                _ = description.getLength(out lengthMs);
            } else {
                instance = existing.Instance;
                finishNaturally = existing.FinishNaturally;
                stream = existing.Stream;
                lengthMs = existing.LengthMs;
            }
            if (command.State is { } state) {
                foreach (var pair in state.Parameters) _ = instance.setParameterValue(pair.Key, pair.Value);
                _ = instance.setVolume(state.Volume); _ = instance.setPitch(state.Pitch); _ = instance.setPaused(state.Paused);
                if (Unpack(state.Attributes) is { } position) _ = instance.set3DAttributes(position);
            }
            if (instance.start() == FMOD.RESULT.OK) {
                instances[command.InstanceId] = new(instance, finishNaturally, stream,
                    Path: command.EventPath, LengthMs: lengthMs, Loop: stream ? new LoopState() : null);
                // A fresh stream has to be observed before the next block is mixed.
                if (stream) {
                    watch.Scan = true;
                    watch.LoopNear = false;
                    if (!finishNaturally) watch.NewStream = true;
                }
                if (command.State?.TimelineMilliseconds is > 0) _ = instance.setTimelinePosition(command.State.TimelineMilliseconds);
            }
            else {
                _ = instance.release();
                throw new InvalidOperationException($"Cannot start replay event {command.EventPath}");
            }
            return;
        }
        if (!instances.TryGetValue(command.InstanceId, out var targetVoice) || !targetVoice.Instance.isValid()) return;
        var target = targetVoice.Instance;
        switch (command.Operation) {
            case "stop" when !targetVoice.FinishNaturally:
                _ = target.stop((FMOD.Studio.STOP_MODE)(int)command.Value.GetValueOrDefault()); break;
            // Released one-shots remain owned until they finish naturally.
            case "release": break;
            case "setPaused": _ = target.setPaused(command.Value.GetValueOrDefault() != 0); break;
            case "setTimelinePosition":
                _ = target.setTimelinePosition((int)command.Value.GetValueOrDefault());
                // A stream seek discards its buffer; prime it again before mixing on.
                if (targetVoice.Stream) {
                    targetVoice.Loop?.Reset();
                    instances[command.InstanceId] = targetVoice with { Primed = false, UnreadySinceMs = -1 };
                    watch.Seeks++;
                    watch.Scan = true;
                    watch.LoopNear = false;
                }
                break;
            case "setParameterValue" when command.Parameter is not null:
                _ = target.setParameterValue(command.Parameter, command.Value.GetValueOrDefault()); break;
            case "setVolume": _ = target.setVolume(command.Value.GetValueOrDefault()); break;
            case "setPitch": _ = target.setPitch(command.Value.GetValueOrDefault()); break;
            case "attributes" when Unpack(command.Attributes) is { } attributes:
                _ = target.set3DAttributes(attributes); break;
        }
    }

    private static FMOD.Studio._3D_ATTRIBUTES? Unpack(float[]? values) {
        if (values is not { Length: 12 } || values.Any(v => !float.IsFinite(v))) return null;
        return new FMOD.Studio._3D_ATTRIBUTES {
            position = new FMOD.VECTOR { x = values[0], y = values[1], z = values[2] },
            velocity = new FMOD.VECTOR { x = values[3], y = values[4], z = values[5] },
            forward = new FMOD.VECTOR { x = values[6], y = values[7], z = values[8] },
            up = new FMOD.VECTOR { x = values[9], y = values[10], z = values[11] }
        };
    }

    private static void Check(FMOD.RESULT result, string operation) {
        if (result != FMOD.RESULT.OK) throw new InvalidOperationException($"FMOD {operation} failed: {result}");
    }
}
