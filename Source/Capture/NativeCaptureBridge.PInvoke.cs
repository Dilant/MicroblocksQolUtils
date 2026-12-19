using System.Runtime.InteropServices;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class NativeCaptureBridge {
    private const string LibraryName = "microblocks_qol_native";

    [DllImport(LibraryName, EntryPoint = "mqol_capture_request_keyframe", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureRequestKeyframe(ulong handle, ulong timestamp);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCaptureStats {
        public uint AbiVersion;
        public uint Running;
        public uint Width;
        public uint Height;
        public uint QueueDepth;
        public ulong FramesCaptured;
        public ulong FramesConsumed;
        public ulong FramesDropped;
        public ulong BytesCaptured;
        public ulong LastFrameUnixNanos;
        public ulong MediaTimeNanos;
        public ulong AudioFramesCaptured;
        public ulong AudioChunksDropped;
    }

    [DllImport(LibraryName, EntryPoint = "mqol_capture_abi_version", CallingConvention = CallingConvention.Cdecl)]
    private static extern uint CaptureAbiVersion();

    [DllImport(LibraryName, EntryPoint = "mqol_capture_create", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureCreate(byte[] config, nuint configLength, out ulong handle);

    [DllImport(LibraryName, EntryPoint = "mqol_capture_start", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureStart(ulong handle);

    [DllImport(LibraryName, EntryPoint = "mqol_capture_stop", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureStop(ulong handle);

    [DllImport(LibraryName, EntryPoint = "mqol_capture_get_stats", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureGetStats(ulong handle, out NativeCaptureStats stats);

    [DllImport(LibraryName, EntryPoint = "mqol_capture_destroy", CallingConvention = CallingConvention.Cdecl)]
    private static extern int CaptureDestroy(ulong handle);

    [DllImport(LibraryName, EntryPoint = "mqol_capture_push_audio", CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe int CapturePushAudio(
        ulong handle,
        float* samples,
        nuint sampleCount,
        uint sampleRate,
        ushort channels,
        ushort busId,
        ulong timestampNanos
    );

    [DllImport(LibraryName, EntryPoint = "mqol_capture_push_frame", CallingConvention = CallingConvention.Cdecl)]
    internal static extern unsafe int CapturePushFrame(ulong handle, byte* pixels, nuint length, uint width, uint height, ulong timestamp);

    [DllImport(LibraryName, EntryPoint = "mqol_capture_last_error", CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint CaptureLastError(IntPtr buffer, nuint capacity);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FinalizeProgressCallback(float progress, IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FinalizeSfxCallback(
        IntPtr clipsJson,
        nuint clipsLength,
        IntPtr sidecarPath,
        nuint sidecarLength,
        IntPtr context
    );

    [DllImport(LibraryName, EntryPoint = "mqol_recording_finalize_with_progress",
        CallingConvention = CallingConvention.Cdecl)]
    private static extern int RecordingFinalizeWithProgress(
        byte[] plan,
        nuint planLength,
        FinalizeProgressCallback? progress,
        IntPtr context,
        FinalizeSfxCallback? renderSfx,
        IntPtr renderSfxContext
    );
}
