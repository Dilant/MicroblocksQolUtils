namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>A recording sink, never an acquisition owner. Every instance subscribes to CaptureSource.</summary>
public sealed class NativeCaptureSession : IDisposable {
    private ulong handle;
    private readonly CaptureSubscription subscription;
    private readonly object gate = new();
    private readonly object stopGate = new();
    private bool videoStarted;
    private ulong origin;
    private ulong keyframeRequestedAt, keyframeAcceptedAt;
    internal ulong KeyframeAcceptedAt => Volatile.Read(ref keyframeAcceptedAt);
    /// <summary>Observer for accepted source frames; attached before the subscription starts.</summary>
    private readonly Action<NativeCaptureSession, ulong>? frameObserved;
    internal void RequestKeyframe(ulong timestamp) {
        lock (gate) {
            NativeCaptureBridge.RequestKeyframe(handle, timestamp);
            Volatile.Write(ref keyframeAcceptedAt, 0);
            Volatile.Write(ref keyframeRequestedAt, timestamp);
        }
    }
    // Publish only after the first frame is accepted. Delivery stats lag the
    // game thread by GPU readback + subscriber queues and are not an edit clock.
    internal double? TimeAt(ulong timestamp) {
        ulong start = Volatile.Read(ref origin);
        return start == 0 ? null : timestamp <= start ? 0 : (timestamp - start) / 1_000_000_000d;
    }
    internal double? TimelineTimeSeconds => Volatile.Read(ref origin) == 0 ? null : TimeAt(SdlFrameSource.ClockNanos());
    internal double? FrameTimeAt(ulong timestamp, uint fps, bool? roundUp = null) {
        ulong start = Volatile.Read(ref origin);
        return start == 0 ? null : CaptureFrameClock.SecondsAt(timestamp, start, fps, roundUp);
    }
    private readonly MusicJournal? musicJournal;
    private readonly AudioEventJournal? audioEventJournal;
    private int stopped;
    internal NativeCaptureSession(ulong handle, string? outputPath, uint fps,
        Action<NativeCaptureSession, ulong>? frameObserved = null) {
        this.handle = handle;
        this.frameObserved = frameObserved;
        musicJournal = outputPath is null ? null : new MusicJournal(outputPath + ".music.jsonl");
        audioEventJournal = outputPath is null ? null : new AudioEventJournal(outputPath + ".sfxevents");
        if (audioEventJournal is not null) {
            AudioEventCapture.SeedListener(audioEventJournal);
            AudioEventCapture.SeedActive(audioEventJournal);
        }
        try {
            // New recordings are fully event-only. No FMOD PCM callback is attached;
            // both SFX and music are rendered after the retained video branch is known.
            subscription = CaptureSource.SubscribeRecording(fps, PushFrame, null,
                musicJournal is null ? null : musicJournal.Accept);
        } catch { musicJournal?.Dispose(); audioEventJournal?.Dispose(); throw; }
    }
    public CaptureStatistics Statistics { get { lock (gate) return handle == 0 ? default : NativeCaptureBridge.GetStats(handle); } }
    public CaptureDeliveryStatistics DeliveryStatistics => new(subscription.DroppedFrames,
        subscription.DroppedAudioChunks, subscription.DroppedMusicEvents, subscription.CallbackErrors);
    public bool HasAudioTap => CaptureSource.AudioAvailable;
    internal Task CompleteInput() {
        // Detach immediately at the stop boundary, not when a busy thread pool
        // eventually schedules encoder teardown. Drain callbacks asynchronously.
        subscription.Complete();
        return subscription.Completion;
    }
    public void Stop() {
        // Concurrent Stop/Dispose callers must all wait for the drain, not destroy a
        // handle while the first caller is still waiting for its callback worker.
        lock (stopGate) {
            if (stopped != 0) return;
            stopped = 1;
            subscription.Complete();
            subscription.Completion.GetAwaiter().GetResult();
            lock (gate) {
                try {
                    if (handle != 0) NativeCaptureBridge.Stop(handle);
                    bool complete = subscription.DroppedMusicEvents == 0 && subscription.CallbackErrors == 0
                        && CaptureSource.MusicError is null && videoStarted;
                    // Finish both journals even if one reports an incomplete stream. This
                    // preserves an explicit footer for every sidecar and avoids leaving the
                    // event journal open when the legacy music journal rejects its input.
                    Exception? journalError = null;
                    try { musicJournal?.Finish(complete); } catch (Exception e) { journalError = e; }
                    try { audioEventJournal?.Finish(complete && AudioEventCapture.Failure is null); }
                    catch (Exception e) { journalError ??= e; }
                    // The journals are deleted after a successful export, so their content
                    // must be summarised here: a recording whose SFX journal holds no start
                    // command can never render gameplay sound effects afterwards.
                    if (audioEventJournal is { } sfxJournal) {
                        LogLevel level = sfxJournal.StartCount > 0 && sfxJournal.DroppedCount == 0
                            ? LogLevel.Info : LogLevel.Warn;
                        Logger.Log(level, "MicroblocksQolUtils/Recorder",
                            $"SFX event journal: {sfxJournal.EventCount} events, "
                            + $"{sfxJournal.StartCount} starts ({sfxJournal.StartBreakdown}), "
                            + $"{sfxJournal.DroppedCount} dropped"
                            + (AudioEventCapture.Failure is { } failure ? $", hook failure: {failure}" : ""));
                    }
                    if (journalError is not null) throw journalError;
                } finally { musicJournal?.Dispose(); audioEventJournal?.Dispose(); }
            }
        }
    }
    private unsafe void PushFrame(CaptureFrame frame) {
        fixed (byte* pixels = frame.Pixels.Span) {
            int status = NativeCaptureBridge.CapturePushFrame(handle, pixels, (nuint)frame.Pixels.Length,
                (uint)frame.Width, (uint)frame.Height, frame.TimestampNanos);
            if (status != 0) throw new InvalidOperationException(NativeCaptureBridge.LastError());
        }
        if (!videoStarted) {
            videoStarted = true;
            Volatile.Write(ref origin, frame.TimestampNanos);
            musicJournal?.Start(origin);
            audioEventJournal?.Start(origin);
        }
        frameObserved?.Invoke(this, frame.TimestampNanos);
        ulong requested = Volatile.Read(ref keyframeRequestedAt);
        if (requested != 0 && frame.TimestampNanos >= requested)
            Interlocked.CompareExchange(ref keyframeAcceptedAt, frame.TimestampNanos, 0);
    }
    public void Dispose() {
        try { Stop(); }
        finally {
            lock (gate) {
                ulong owned = handle; handle = 0;
                if (owned != 0) NativeCaptureBridge.Destroy(owned);
            }
        }
    }
}
