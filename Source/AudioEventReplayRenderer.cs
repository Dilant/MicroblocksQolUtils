using System.Runtime.InteropServices;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Replays the SFX journal through an independent FMOD Studio system.
/// The live Celeste system is never switched to an NRT output and is never used for replay.</summary>
internal static class AudioEventReplayRenderer {
    private const int SampleRate = 48_000;
    private const int Channels = 2;
    private const int MaxRenderTailSeconds = 2;
    private static readonly object RenderGate = new();
    // A stream that has not buffered within this wall-clock budget is rendered as-is
    // (e.g. a disk stall); it must never hang finalization.
    private const int MaxStreamPrimeMilliseconds = 3000;
    // A streamed event decodes ahead on FMOD's wall-clock stream thread. A loop wrap and a
    // stream seek both invalidate that buffer, and FMOD then needs wall time before the
    // next mixed block is audible: rendering flat out mixes those blocks as silence (or
    // cuts the loop's crossfade). Pause the virtual timeline for a few milliseconds right
    // there instead of throttling the whole render down to real time.
    private const double LoopPrimeLeadSeconds = 0.05;
    private const int StreamPauseWaitMilliseconds = 5;
    // A stream longer than the buffer keeps draining even without a loop point.
    private const double PeriodicStreamPrimeIntervalSeconds = 1.0;
    private const int MusicPeriodicStreamPrimeWaitMilliseconds = 10;
    private const int SfxPeriodicStreamPrimeWaitMilliseconds = 150;
    // A fresh stream starts with an empty buffer; let its opening fade play at real time.
    private const double StreamStartSlowSeconds = 1.0;

    private const uint StreamBufferBytes = 1024 * 1024;
    // Upper bound on total real-time waiting for streamed voices.
    private const int MaxStreamPrimeTotalMilliseconds = 60_000;
    // A streamed event that has not exposed a mixer channel within this window cannot be
    // primed at all. Waiting on it is what used to burn the whole budget on one event.
    private const int OpaqueStreamMilliseconds = 500;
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

    private enum StreamState { Ready, Unready, Unknown }

    /// <summary>What one walk of a streamed voice's mixer graph observed.</summary>
    private struct StreamProbe {
        internal StreamState State;
        internal bool Starving;
        internal bool NearLoopEnd;
    }

    /// <summary>Streamed-voice observations and pacing state for one offline render.
    /// Counters are diagnostics; Scan, Seeks, NewStream and LoopNear drive pacing.</summary>
    private sealed class StreamWatch {
        /// <summary>Output blocks mixed while a streamed voice was starving. Each one is
        /// silent or clipped in the export, so this is the audible glitch count.</summary>
        internal int StarvingBlocks;
        /// <summary>Starving blocks whose voice had already been primed: the current
        /// policy never re-primes those, so the defect survives the render.</summary>
        internal int StarvingWhilePrimedBlocks;
        /// <summary>Seeks applied to a streamed voice; each one drops its buffer.</summary>
        internal int Seeks;
        /// <summary>Streamed events that never exposed a channel and left stream priming.</summary>
        internal int OpaqueStreams;
        /// <summary>Set once a prime round actually times out; keeps the warning from
        /// repeating for every later stream that primes normally.</summary>
        internal bool PrimeTimeoutWarned;
        /// <summary>Set by a new stream, a seek or a starving observation. Priming only
        /// re-walks the mixer graph while this is set: one walk is cheap, but the prime
        /// round around it costs a full update plus a sleep, once per output block.</summary>
        internal bool Scan = true;
        internal bool BudgetExhausted;
        /// <summary>Loop boundaries a streamed voice was about to cross: the render paused
        /// there so the next loop iteration was decoded before it was mixed.</summary>
        internal int LoopPrimes;
        /// <summary>Stream seeks that were followed by a short pause for the same reason.</summary>
        internal int SeekPrimes;
        /// <summary>Periodic pauses that keep a long streamed sound from running dry.</summary>
        internal int PeriodicPrimes;
        /// <summary>Set when a new looping stream starts; the next block begins its slow
        /// start so the opening fade is not skipped.</summary>
        internal bool NewStream;
        /// <summary>Computed by the last observation: a streamed voice is near its loop end.</summary>
        internal bool LoopNear;
    }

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

    /// <summary>True while an unprimed stream still needs real time to buffer. Only walks
    /// the mixer graph when something can have changed since the last walk.</summary>
    private static bool NeedsPrime(Dictionary<ulong, ReplayVoice> instances, StreamWatch watch,
        long nowMs) {
        if (!watch.Scan) return false;
        bool need = false, stale = false;
        foreach (var (id, voice) in instances.ToArray()) {
            if (!voice.Stream || voice.Primed) continue;
            StreamProbe probe = ProbeStream(voice);
            switch (probe.State) {
                case StreamState.Ready:
                    break;
                case StreamState.Unready:
                    need = stale = true;
                    if (voice.UnreadySinceMs < 0) instances[id] = voice with { UnreadySinceMs = nowMs };
                    break;
                default:
                    // Unknown: the event has not created a channel yet. Give it a moment,
                    // then stop counting it: nothing can be observed, so waiting on it only
                    // consumes the shared budget (previously 3s at a time, forever).
                    if (voice.UnreadySinceMs < 0) {
                        instances[id] = voice with { UnreadySinceMs = nowMs };
                        need = stale = true;
                        break;
                    }
                    if (nowMs - voice.UnreadySinceMs < OpaqueStreamMilliseconds) {
                        need = stale = true;
                        break;
                    }
                    instances[id] = voice with { Primed = true, Opaque = true };
                    watch.OpaqueStreams++;
                    Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
                        $"Streamed event {Describe(voice)} exposed no channel in "
                        + $"{OpaqueStreamMilliseconds}ms; dropped from stream priming so it cannot "
                        + "consume the shared budget");
                    break;
            }
        }
        watch.Scan = stale;
        return need;
    }

    /// <summary>Streamed events decode on FMOD's wall-clock stream thread while this
    /// renderer runs far faster than real time, so a fresh stream would be mixed as
    /// digital silence until it catches up. Freeze the virtual timeline (paused master,
    /// no captured frames) and give the stream real time until it is audibly ready.</summary>
    private static long PrimeStreams(FMOD.Studio.System studio, FMOD.ChannelGroup master,
        MixerCapture capture, Dictionary<ulong, ReplayVoice> instances, long budgetMilliseconds,
        StreamWatch watch, long nowMs) {
        if (budgetMilliseconds <= 0 || !NeedsPrime(instances, watch, nowMs)) return 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        bool timedOut = true;
        Check(master.setPaused(true), "pause offline mix for stream priming");
        capture.Hold = true;
        try {
            // The first update lets Studio create the instrument channels and sounds.
            do {
                Check(studio.update(), "offline Studio update");
                if (!NeedsPrime(instances, watch, nowMs + clock.ElapsedMilliseconds)) {
                    timedOut = false;
                    break;
                }
                Thread.Sleep(1);
            } while (clock.ElapsedMilliseconds < budgetMilliseconds);
        } finally {
            capture.Hold = false;
            _ = master.setPaused(false);
        }
        MarkPrimed(instances, watch, timedOut);
        watch.Scan = false;
        return clock.ElapsedMilliseconds;
    }

    private static void MarkPrimed(Dictionary<ulong, ReplayVoice> instances, StreamWatch watch,
        bool timedOut) {
        int forced = 0;
        foreach (var (id, voice) in instances.ToArray())
            if (voice.Stream && !voice.Primed) {
                instances[id] = voice with { Primed = true };
                forced++;
            }
        // Streams that became ready are marked silently; only a round that actually ran
        // out of time is a budget problem worth reporting.
        if (forced == 0 || !timedOut || watch.PrimeTimeoutWarned) return;
        watch.PrimeTimeoutWarned = true;
        Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/OfflineAudio",
            $"Stream priming timed out on {forced} streamed event(s); they render as-is");
    }

    /// <summary>Observes streamed voices after each mixed block: counts starving blocks
    /// and decides whether a loop boundary needs a pause before the next block. An event
    /// that wraps before its reported length is learned from its first wrap.</summary>
    private static void ObserveStreams(Dictionary<ulong, ReplayVoice> instances, StreamWatch watch) {
        bool starving = false, primed = false, near = false;
        double leadMs = LoopPrimeLeadSeconds * 1000d;
        foreach (var (voiceId, voice) in instances.ToArray()) {
            if (!voice.Stream) continue;
            StreamProbe probe = ProbeStream(voice);
            if (probe.Starving) {
                starving = true;
                if (voice.Primed) primed = true;
                else watch.Scan = true;
            }
            if (voice.Instance.getPlaybackState(out var state) == FMOD.RESULT.OK
                && state is FMOD.Studio.PLAYBACK_STATE.STOPPED or FMOD.Studio.PLAYBACK_STATE.STOPPING) continue;
            if (voice.Instance.getPaused(out bool paused) == FMOD.RESULT.OK && paused) continue;
            if (!probe.Starving && probe.State == StreamState.Unready && voice.Primed) {
                // A fresh stream can report Ready for one probe and drop back while FMOD is
                // still opening it (getOpenState goes back to SETPOSITION after the first
                // mixed block). A prime round that ended on that probe must wait again
                // instead of leaving the voice marked done while it mixes silence.
                instances[voiceId] = voice with { Primed = false, UnreadySinceMs = -1 };
                watch.Scan = true;
            } else if (!probe.Starving && probe.State != StreamState.Ready && !voice.Primed && !voice.Opaque) {
                // An unprimed stream without a channel yet is scanned again until FMOD
                // exposes one, or NeedsPrime gives up on it as unobservable.
                watch.Scan = true;
            }
            int loopEnd = voice.LengthMs;
            if (voice.Instance.getTimelinePosition(out int timeline) == FMOD.RESULT.OK) {
                if (voice.Loop is { } loop) {
                    if (loop.LastTimelineMs >= 0 && timeline < loop.LastTimelineMs)
                        loop.LoopEndMs = Math.Max(loop.LoopEndMs, loop.LastTimelineMs);
                    loop.LastTimelineMs = timeline;
                    if (loop.LoopEndMs > 0) loopEnd = loop.LoopEndMs;
                }
                if (loopEnd > 0 && timeline >= loopEnd - leadMs && timeline <= loopEnd + leadMs)
                    near = true;
            }
            if (probe.NearLoopEnd) near = true;
        }
        watch.LoopNear = near;
        if (!starving) return;
        watch.StarvingBlocks++;
        if (primed) watch.StarvingWhilePrimedBlocks++;
    }

    private static bool HasPlayingStream(Dictionary<ulong, ReplayVoice> instances) {
        foreach (var voice in instances.Values) {
            if (!voice.Stream) continue;
            if (voice.Instance.getPlaybackState(out var state) == FMOD.RESULT.OK
                && state is FMOD.Studio.PLAYBACK_STATE.STOPPED or FMOD.Studio.PLAYBACK_STATE.STOPPING) continue;
            if (voice.Instance.getPaused(out bool paused) == FMOD.RESULT.OK && paused) continue;
            return true;
        }
        return false;
    }

    /// <summary>Lets FMOD's stream thread catch up. Only the wall clock advances: calling
    /// studio.update() here would consume the stream buffer while the mix is paused.</summary>
    private static long PauseForStreamData(int milliseconds) {
        Thread.Sleep(milliseconds);
        return milliseconds;
    }

    /// <summary>Pumps the studio with the mix held and the master paused, the way the prime
    /// loop does: a stream seek needs update() calls to decode from the new position, and
    /// FMOD reports the sound as PLAYING in the meantime, so nothing else would wait for
    /// it. Nothing is mixed or written while this runs.</summary>
    private static long PumpForStreamData(FMOD.Studio.System studio, FMOD.ChannelGroup master,
        MixerCapture capture, int milliseconds) {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Check(master.setPaused(true), "pause offline mix for stream seek");
        capture.Hold = true;
        try {
            do {
                Check(studio.update(), "offline Studio update (stream seek)");
                Thread.Sleep(1);
            } while (clock.ElapsedMilliseconds < milliseconds);
        } finally {
            capture.Hold = false;
            _ = master.setPaused(false);
        }
        return clock.ElapsedMilliseconds;
    }

    private static string Describe(ReplayVoice voice) =>
        voice.Path.Length > 0 ? voice.Path : $"instance {voice.Instance}";

    private static StreamProbe ProbeStream(ReplayVoice voice) {
        StreamProbe probe = new() { State = StreamState.Ready };
        if (!voice.Instance.isValid()) return probe;
        if (voice.Instance.getPlaybackState(out var state) != FMOD.RESULT.OK) return probe;
        if (state is FMOD.Studio.PLAYBACK_STATE.STOPPED or FMOD.Studio.PLAYBACK_STATE.STOPPING) return probe;
        if (state == FMOD.Studio.PLAYBACK_STATE.STARTING) probe.State = StreamState.Unready;
        if (voice.Instance.getChannelGroup(out var group) != FMOD.RESULT.OK || !group.isValid()) {
            // Distinguish "no channel yet" from "not buffered yet": only the latter can be
            // fixed by waiting, and conflating them is what made NeedsPrime always true.
            if (probe.State == StreamState.Ready) probe.State = StreamState.Unknown;
            return probe;
        }
        int channels = 0;
        ProbeGroup(group, ref probe, ref channels, 0);
        if (channels == 0 && probe.State == StreamState.Ready) probe.State = StreamState.Unknown;
        return probe;
    }

    private static void ProbeGroup(FMOD.ChannelGroup group, ref StreamProbe probe, ref int channels,
        int depth) {
        if (depth > 16) return;
        if (group.getNumChannels(out int count) == FMOD.RESULT.OK)
            for (int i = 0; i < count; i++) {
                if (group.getChannel(i, out var channel) != FMOD.RESULT.OK || !channel.isValid()) continue;
                if (channel.getCurrentSound(out var sound) != FMOD.RESULT.OK || !sound.isValid()) continue;
                channels++;
                if (sound.getOpenState(out var open, out _, out bool starving, out _)
                    != FMOD.RESULT.OK) continue;
                if (starving) {
                    probe.Starving = true;
                    probe.State = StreamState.Unready;
                }
                if (open is FMOD.OPENSTATE.LOADING or FMOD.OPENSTATE.BUFFERING
                    or FMOD.OPENSTATE.CONNECTING or FMOD.OPENSTATE.SEEKING or FMOD.OPENSTATE.SETPOSITION)
                    probe.State = StreamState.Unready;
                if (channel.getPosition(out uint position, FMOD.TIMEUNIT.PCM) == FMOD.RESULT.OK
                    && sound.getLoopPoints(out uint loopStart, FMOD.TIMEUNIT.PCM, out uint loopEnd,
                        FMOD.TIMEUNIT.PCM) == FMOD.RESULT.OK
                    && loopEnd > loopStart && position >= loopStart && position < loopEnd
                    && loopEnd - position <= LoopPrimeLeadSeconds * SampleRate)
                    probe.NearLoopEnd = true;
            }
        if (group.getNumGroups(out int groups) == FMOD.RESULT.OK)
            for (int i = 0; i < groups; i++)
                if (group.getGroup(i, out var child) == FMOD.RESULT.OK && child.isValid())
                    ProbeGroup(child, ref probe, ref channels, depth + 1);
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

    private static Dictionary<string, Guid> LoadBanks(FMOD.Studio.System studio, IReadOnlyList<AudioCommand> commands) {
        string root = FindCelesteRoot();
        string bankRoot = Path.Combine(root, "Content", "FMOD", "Desktop");
        string[] names = ["Master Bank.bank", "Master Bank.strings.bank", "sfx.bank", "ui.bank", "dlc_sfx.bank",
            "music.bank", "dlc_music.bank"];
        foreach (string name in names) {
            string path = Path.Combine(bankRoot, name);
            if (!File.Exists(path)) continue;
            Check(studio.loadBankFile(path, FMOD.Studio.LOAD_BANK_FLAGS.NORMAL, out var bank), $"load bank {name}");
            if (bank.isValid()) Check(bank.loadSampleData(), $"load samples {name}");
        }
        // Mod banks frequently have no strings bank: Everest resolves their .guids
        // aliases itself. Recreate both the bank and that lookup in the offline
        // system instead of treating an unknown path as a successfully silent event.
        HashSet<string> wanted = commands.Where(c => c.Operation == "start")
            .Select(c => c.EventPath).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, Guid> eventIds = new(StringComparer.Ordinal);
        foreach (var (asset, liveBank) in Audio.Banks.ModCache.ToArray()) {
            if (!liveBank.isValid()) continue;
            Check(liveBank.getEventList(out var events), $"enumerate bank {asset.PathVirtual}");
            bool needed = false;
            foreach (var description in events) {
                string path = Audio.GetEventName(description) ?? "";
                Check(description.getID(out Guid id), $"identify event {path}");
                if (!wanted.Contains(path) && !wanted.Contains("guid://" + id)) continue;
                eventIds[path] = id;
                needed = true;
            }
            if (!needed) continue;
            // Stream works for both unpacked and ZIP-backed Everest assets. FMOD's
            // loadBankMemory copies the bytes, so no live bank/stream is reused.
            using Stream input = asset.Stream;
            using MemoryStream bytes = new();
            input.CopyTo(bytes);
            Check(studio.loadBankMemory(bytes.ToArray(), FMOD.Studio.LOAD_BANK_FLAGS.NORMAL, out var bank),
                $"load mod bank {asset.PathVirtual}");
            Check(bank.loadSampleData(), $"load mod samples {asset.PathVirtual}");
        }
        Check(studio.flushSampleLoading(), "flush FMOD samples");
        return eventIds;
    }

    private static string FindCelesteRoot() {
        string root = Environment.GetEnvironmentVariable("CELESTE_ROOT")
            ?? Path.GetDirectoryName(typeof(Audio).Assembly.Location)!;
        if (!File.Exists(Path.Combine(root, "Celeste.dll")))
            throw new DirectoryNotFoundException($"Celeste installation not found: {root}");
        return root;
    }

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
        if (command.EventPath.StartsWith("event:/music/", StringComparison.OrdinalIgnoreCase)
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
                if (resolved != FMOD.RESULT.OK
                    && command.EventPath.StartsWith("snapshot:/", StringComparison.OrdinalIgnoreCase)) {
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

    private sealed class MixerCapture : IDisposable {
        private readonly BinaryWriter writer;
        private readonly IReadOnlyList<RecordingClip>? clips;
        private int clipIndex;
        private long clipOutputStart;
        private double clipOutputEndSeconds;
        private readonly ushort busId;
        private long timelineFrame;
        private float[] monoToStereo = [];
        private Exception? failure;
        internal long WrittenFrames { get; private set; }
        /// <summary>Largest absolute sample written; zero means the track is digital silence.</summary>
        internal float Peak { get; private set; }
        /// <summary>While set, mixed blocks belong to no output time and are discarded.</summary>
        internal volatile bool Hold;
        internal double TimeSeconds => timelineFrame / (double)SampleRate;
        private FMOD.DSP dsp = default!;
        private FMOD.DSP_READCALLBACK? callback;
        internal MixerCapture(string path, IReadOnlyList<RecordingClip>? clips, ushort busId) {
            this.clips = clips;
            clipOutputEndSeconds = clips is { Count: > 0 } ? clips[0].DurationSeconds : 0;
            this.busId = busId;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            writer = new BinaryWriter(File.Create(path));
            writer.Write("MQOLAUD1"u8.ToArray());
        }
        internal void SetTime(double seconds) => timelineFrame = (long)Math.Round(seconds * SampleRate);
        internal void ThrowIfFailed() {
            if (failure is not null) throw new IOException("Cannot write offline SFX samples", failure);
        }
        internal void Attach(FMOD.System system, FMOD.ChannelGroup group) {
            MixerCapture owner = this;
            callback = (ref FMOD.DSP_STATE state, IntPtr input, IntPtr output, uint length,
                int inputChannels, ref int outputChannels) => owner.Read(input, output, length, inputChannels, ref outputChannels);
            FMOD.DSP_DESCRIPTION description = new() {
                pluginsdkversion = FMOD.VERSION.number, name = "MQOL offline SFX".PadRight(32, '\0').ToCharArray(),
                version = 1, numinputbuffers = 1, numoutputbuffers = 1, read = callback
            };
            Check(system.createDSP(ref description, out dsp), "create offline capture DSP");
            Check(group.addDSP(FMOD.CHANNELCONTROL_DSP_INDEX.TAIL, dsp), "attach offline capture DSP");
        }
        private FMOD.RESULT Read(IntPtr input, IntPtr output, uint length, int inputChannels, ref int outputChannels) {
            if (input == IntPtr.Zero || output == IntPtr.Zero || inputChannels <= 0) return FMOD.RESULT.OK;
            outputChannels = inputChannels;
            if (Hold) return FMOD.RESULT.OK;
            try {
                if (inputChannels is not (1 or Channels)) throw new InvalidDataException($"Offline FMOD mixed {inputChannels} channels");
                unsafe {
                    ReadOnlySpan<float> samples = new((void*)input, checked((int)length * inputChannels));
                    samples.CopyTo(new Span<float>((void*)output, samples.Length));
                    if (inputChannels == 1) {
                        int count = checked((int)length * Channels);
                        if (monoToStereo.Length < count) monoToStereo = new float[count];
                        for (int frame = 0; frame < (int)length; frame++)
                            monoToStereo[frame * 2] = monoToStereo[frame * 2 + 1] = samples[frame];
                        samples = monoToStereo.AsSpan(0, count);
                    }
                    for (int first = 0; first < (int)length;) {
                        long frame = timelineFrame + first;
                        int frames = Math.Min(8192, (int)length - first);
                        if (clips is not null) {
                            while (clipIndex < clips.Count && frame >= (long)Math.Round(clipOutputEndSeconds * SampleRate)) {
                                clipOutputStart = (long)Math.Round(clipOutputEndSeconds * SampleRate);
                                if (++clipIndex < clips.Count) clipOutputEndSeconds += clips[clipIndex].DurationSeconds;
                            }
                            if (clipIndex == clips.Count) break;
                            frames = (int)Math.Min(frames, (long)Math.Round(clipOutputEndSeconds * SampleRate) - frame);
                            // The native muxer consumes source-clock chunks. Map the
                            // continuous mix back to each retained interval, splitting
                            // DSP blocks exactly at edits (never drop a partial block).
                            frame = (long)Math.Round(clips[clipIndex].StartSeconds * SampleRate) + frame - clipOutputStart;
                        }
                        writer.Write((ulong)(frame * 1_000_000_000L / SampleRate));
                        writer.Write(SampleRate); writer.Write((ushort)Channels); writer.Write(busId);
                        writer.Write((uint)frames); writer.Write((uint)(frames * Channels));
                        writer.Write(MemoryMarshal.AsBytes(samples.Slice(first * Channels, frames * Channels)));
                        WrittenFrames += frames;
                        for (int sample = 0; sample < frames * Channels; sample++) {
                            float value = Math.Abs(samples[first * Channels + sample]);
                            if (value > Peak) Peak = value;
                        }
                        first += frames;
                    }
                }
            } catch (Exception exception) { failure ??= exception; }
            timelineFrame += length;
            return FMOD.RESULT.OK;
        }
        internal void Detach(FMOD.ChannelGroup group) {
            if (dsp.isValid()) _ = group.removeDSP(dsp);
        }
        public void Dispose() => writer.Dispose();
    }
}
