namespace Celeste.Mod.MicroblocksQolUtils;

internal static partial class AudioEventReplayRenderer {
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
}
