using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class NativeCaptureBridge {
    private const uint ExpectedAbiVersion = 11;
    private static bool initialized;
    private static bool available;
    private static string? loadError;

    public static bool Available => available;

    public static void InitializeFromMod(EverestModuleMetadata metadata) {
        ArgumentNullException.ThrowIfNull(metadata);
        try {
            AndroidNativeLibrary.Load(metadata);
        } catch (Exception exception) {
            // A missing optional native backend must not prevent the managed QoL
            // module (touch controls, transitions, HUD, etc.) from loading.
            Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder",
                $"Android native backend unavailable; continuing without capture: {exception.Message}");
        }
        Initialize(null);
    }

    public static void Initialize(string? nativeDirectory) {
        if (initialized) return;
        initialized = true;
        try {
            uint abi = CaptureAbiVersion();
            if (abi != ExpectedAbiVersion)
                throw new InvalidDataException($"native ABI {abi} != expected {ExpectedAbiVersion}");
            available = true;
            Logger.Log(LogLevel.Info, "MicroblocksQolUtils/Recorder",
                "Loaded native capture backend through Everest's platform library resolver");
        } catch (Exception exception) {
            available = false;
            loadError = $"cannot load native capture backend through Everest: {exception}";
            Logger.Log(LogLevel.Error, "MicroblocksQolUtils/Recorder", loadError);
        }
    }

    public static NativeCaptureSession Start(int fps, int queueCapacity = 3) {
        return StartCore(fps, queueCapacity, null, "auto", 12_000);
    }

    public static NativeCaptureSession StartRecording(
        int fps,
        string outputPath,
        string encoder,
        int bitrateKbps,
        int queueCapacity = 3,
        Action<NativeCaptureSession, ulong>? frameObserved = null
    ) {
        return StartCore(fps, queueCapacity, Path.GetFullPath(outputPath), encoder, bitrateKbps,
            frameObserved);
    }

    private static NativeCaptureSession StartCore(
        int fps,
        int queueCapacity,
        string? outputPath,
        string encoder,
        int bitrateKbps,
        Action<NativeCaptureSession, ulong>? frameObserved = null
    ) {
        EnsureAvailable();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new {
            fps,
            queue_capacity = queueCapacity,
            output_path = outputPath,
            encoder,
            bitrate_kbps = bitrateKbps
        });
        int status = CaptureCreate(json, (nuint)json.Length, out ulong handle);
        ThrowIfFailed(status, "create");
        try {
            ThrowIfFailed(CaptureStart(handle), "start");
            return new NativeCaptureSession(handle, outputPath, (uint)fps, frameObserved);
        } catch {
            CaptureDestroy(handle);
            throw;
        }
    }

    public static Task FinalizeRecordingAsync(
        IReadOnlyList<RecordingClip> clips,
        string outputPath,
        string encoder,
        int bitrateKbps,
        int fps,
        bool reconstructBgm,
        bool removeFreezeFrames,
        string bgmEventMapFile,
        Action<double>? progress = null
    ) => FinalizeRecordingAsync(clips, outputPath, encoder, bitrateKbps, fps,
        reconstructBgm, removeFreezeFrames, bgmEventMapFile, false, null, progress);

    public static Task FinalizeRecordingAsync(
        IReadOnlyList<RecordingClip> clips,
        string outputPath,
        string encoder,
        int bitrateKbps,
        int fps,
        bool reconstructBgm,
        bool removeFreezeFrames,
        string bgmEventMapFile,
        bool preferVideoCopy,
        // null = legacy whole-file freeze scan (recordings without capture markers).
        IReadOnlyList<(double Start, double End)>? freezeWindows = null,
        Action<double>? progress = null
    ) {
        EnsureAvailable();
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(new {
            clips = clips.Select(clip => new {
                source = Path.GetFullPath(clip.Source),
                start_seconds = clip.StartSeconds,
                duration_seconds = clip.DurationSeconds,
                music_event = clip.MusicEvent,
                music_timeline_milliseconds = clip.MusicTimelineMilliseconds,
                seamless_from_previous = clip.SeamlessFromPrevious,
                bgm_follows_video = clip.BgmFollowsVideo
            }),
            output_path = Path.GetFullPath(outputPath),
            encoder,
            bitrate_kbps = bitrateKbps,
            fps,
            reconstruct_bgm = reconstructBgm,
            remove_freeze_frames = removeFreezeFrames,
            prefer_video_copy = preferVideoCopy,
            // null keeps the legacy whole-file freeze scan for older recordings.
            freeze_markers = freezeWindows is null ? null : freezeWindows.Select(window => new {
                start_seconds = window.Start,
                end_seconds = window.End
            }),
            bgm_event_map_file = string.IsNullOrWhiteSpace(bgmEventMapFile)
                ? ""
                : Path.GetFullPath(Environment.ExpandEnvironmentVariables(bgmEventMapFile))
        });
        return Task.Run(() => {
            GCHandle progressHandle = default;
            FinalizeProgressCallback? callback = null;
            GCHandle sfxHandle = default;
            FinalizeSfxCallback? sfxCallback = null;
            SfxRenderContext? sfxContext = null;
            bool hasAudio = clips.Any(clip => File.Exists(Path.GetFullPath(clip.Source) + ".sfxevents")
                || File.Exists(Path.GetFullPath(clip.Source) + ".music.jsonl"));
            FinalizeProgressContext? progressContext = progress is null
                ? null
                : new FinalizeProgressContext(progress, hasAudio);
            try {
                if (progressContext is not null) {
                    progressHandle = GCHandle.Alloc(progressContext);
                    callback = ReportFinalizeProgress;
                }
                if (hasAudio) {
                    sfxContext = new SfxRenderContext(reconstructBgm, progressContext);
                    sfxHandle = GCHandle.Alloc(sfxContext);
                    sfxCallback = RenderSfx;
                }
                ThrowIfFailed(RecordingFinalizeWithProgress(
                    json,
                    (nuint)json.Length,
                    callback,
                    progressHandle.IsAllocated ? GCHandle.ToIntPtr(progressHandle) : IntPtr.Zero,
                    sfxCallback,
                    sfxHandle.IsAllocated ? GCHandle.ToIntPtr(sfxHandle) : IntPtr.Zero
                ), sfxContext?.Error is Exception error ? $"finalize SFX ({error.Message})" : "finalize");
                LastFinalizeMissingSfx = sfxContext?.SfxMissing ?? sfxCallback is null;
                if (LastFinalizeMissingSfx)
                    Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder",
                        "Exported video has no gameplay SFX track; keeping the source files for a re-render");
                progress?.Invoke(1d);
                GC.KeepAlive(callback);
                GC.KeepAlive(sfxCallback);
            } finally {
                if (progressHandle.IsAllocated) progressHandle.Free();
                if (sfxHandle.IsAllocated) sfxHandle.Free();
            }
        });
    }

    private static void EnsureAvailable() {
        Initialize(null);
        if (!available) throw new DllNotFoundException(loadError ?? "native capture backend is unavailable");
    }

    private static void ThrowIfFailed(int status, string operation) {
        if (status == 0) return;
        throw new InvalidOperationException($"native capture {operation} failed ({status}): {LastError()}");
    }

    internal static string LastError() {
        nuint required = CaptureLastError(IntPtr.Zero, 0);
        if (required <= 1 || required > 64 * 1024) return "unknown native error";
        byte[] bytes = new byte[(int)required];
        unsafe {
            fixed (byte* pointer = bytes) CaptureLastError((IntPtr)pointer, (nuint)bytes.Length);
        }
        int length = Array.IndexOf(bytes, (byte)0);
        if (length < 0) length = bytes.Length;
        return Encoding.UTF8.GetString(bytes, 0, length);
    }

    internal static CaptureStatistics GetStats(ulong handle) {
        ThrowIfFailed(CaptureGetStats(handle, out NativeCaptureStats stats), "stats");
        return new CaptureStatistics(
            stats.Running != 0,
            stats.Width,
            stats.Height,
            stats.QueueDepth,
            stats.FramesCaptured,
            stats.FramesConsumed,
            stats.FramesDropped,
            stats.BytesCaptured,
            stats.LastFrameUnixNanos,
            stats.MediaTimeNanos,
            stats.AudioFramesCaptured,
            stats.AudioChunksDropped
        );
    }

    internal static void Stop(ulong handle) {
        int status = CaptureStop(handle);
        if (status != 0 && status != -4) ThrowIfFailed(status, "stop");
    }

    internal static void RequestKeyframe(ulong handle, ulong timestamp) =>
        ThrowIfFailed(CaptureRequestKeyframe(handle, timestamp), "request keyframe");

    internal static void Destroy(ulong handle) {
        int status = CaptureDestroy(handle);
        if (status != 0 && status != -2) ThrowIfFailed(status, "destroy");
    }
}

public readonly record struct CaptureDeliveryStatistics(long DroppedFrames, long DroppedAudioChunks,
    long DroppedMusicEvents, long CallbackErrors);

public readonly record struct CaptureStatistics(
    bool Running,
    uint Width,
    uint Height,
    uint QueueDepth,
    ulong FramesCaptured,
    ulong FramesConsumed,
    ulong FramesDropped,
    ulong BytesCaptured,
    ulong LastFrameUnixNanos,
    ulong MediaTimeNanos,
    ulong AudioFramesCaptured,
    ulong AudioChunksDropped
) {
    public double MediaTimeSeconds => MediaTimeNanos / 1_000_000_000.0;
}
