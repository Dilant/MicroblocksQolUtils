using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class NativeCaptureBridge {
    private sealed class FinalizeProgressContext {
        private readonly Action<double> callback;
        private readonly double audioShare;
        private bool audioActive;

        internal FinalizeProgressContext(Action<double> callback, bool audioActive) {
            this.callback = callback;
            this.audioActive = audioActive;
            audioShare = audioActive ? 0.15d : 0d;
        }

        internal void Audio(double value) {
            if (!audioActive) return;
            callback(Math.Clamp(value, 0d, 1d) * audioShare);
        }

        internal void EndAudio() => audioActive = false;

        internal void Native(double value) {
            if (audioActive) return;
            callback(audioShare + Math.Clamp(value, 0d, 1d) * (1d - audioShare));
        }
    }

    private sealed class SfxRenderContext {
        private readonly FinalizeProgressContext? progress;
        internal SfxRenderContext(bool reconstructBgm, FinalizeProgressContext? progress) {
            ReconstructBgm = reconstructBgm;
            this.progress = progress;
        }
        public bool ReconstructBgm { get; }
        internal void ReportAudio(double value) => progress?.Audio(value);
        internal void EndAudio() => progress?.EndAudio();
        public Exception? Error;
        /// <summary>The export's SFX track is missing or silent; callers keep the sources.</summary>
        public bool SfxMissing;
    }

    /// <summary>Set by the last finalize call: its SFX track was missing or silent.</summary>
    internal static bool LastFinalizeMissingSfx { get; private set; }

    private sealed record FinalizeClipDto(
        [property: JsonPropertyName("source")] string Source,
        [property: JsonPropertyName("start_seconds")] double StartSeconds,
        [property: JsonPropertyName("duration_seconds")] double DurationSeconds,
        [property: JsonPropertyName("music_event")] string? MusicEvent = null,
        [property: JsonPropertyName("music_timeline_milliseconds")] int MusicTimelineMilliseconds = 0,
        [property: JsonPropertyName("seamless_from_previous")] bool SeamlessFromPrevious = false,
        [property: JsonPropertyName("bgm_follows_video")] bool BgmFollowsVideo = false
    );

    private static int RenderSfx(
        IntPtr clipsJson,
        nuint clipsLength,
        IntPtr sidecarPath,
        nuint sidecarLength,
        IntPtr context
    ) {
        try {
            if (context == IntPtr.Zero) return 1;
            SfxRenderContext renderContext = (SfxRenderContext?)GCHandle.FromIntPtr(context).Target
                ?? throw new InvalidOperationException("SFX renderer context was lost");
            if (clipsLength > int.MaxValue || sidecarLength > int.MaxValue)
                throw new InvalidDataException("native SFX render request is too large");
            byte[] json = new byte[(int)clipsLength];
            Marshal.Copy(clipsJson, json, 0, json.Length);
            string sidecar = Encoding.UTF8.GetString(ReadNativeBytes(sidecarPath, (int)sidecarLength));
            FinalizeClipDto[] effective = JsonSerializer.Deserialize<FinalizeClipDto[]>(json)
                ?? throw new InvalidDataException("native SFX render clip list is empty");
            RecordingClip[] clips = effective.Select(clip => new RecordingClip(
                Path.GetFullPath(clip.Source), clip.StartSeconds, clip.DurationSeconds,
                clip.MusicEvent ?? string.Empty, clip.MusicTimelineMilliseconds,
                clip.SeamlessFromPrevious, clip.BgmFollowsVideo)).ToArray();
            if (clips.Length == 0) throw new InvalidDataException("native SFX render clip list is empty");
            string journal = clips[0].Source + ".sfxevents";
            string musicJournal = clips[0].Source + ".music.jsonl";
            bool hasJournal = File.Exists(journal);
            bool hasMusicJournal = File.Exists(musicJournal);
            long journalBytes = hasJournal ? new FileInfo(journal).Length : -1;
            Logger.Log(LogLevel.Info, "MicroblocksQolUtils/Recorder/EventReplay",
                $"Export {clips.Length} clip(s) from {Path.GetFileName(clips[0].Source)}: "
                + $"SFX journal {(journalBytes < 0 ? "missing" : journalBytes + " bytes")}");
            double sfxShare = !hasJournal ? 0d : hasMusicJournal ? 0.5d : 1d;
            double musicBase = hasJournal && hasMusicJournal ? 0.5d : 0d;
            double musicShare = hasMusicJournal ? 1d - musicBase : 0d;
            // A missing journal is not an export failure: the video is still valid and the
            // music journal can still be mixed. It must never pass silently, though, because
            // the result is a recording whose gameplay SFX are simply absent.
            if (!hasJournal) {
                renderContext.SfxMissing = true;
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/EventReplay",
                    $"SFX event journal is missing ({journal}); exporting with music only");
            } else if (!AudioEventReplayRenderer.RenderToSidecar(journal, sidecar, clips,
                           progress => renderContext.ReportAudio(progress * sfxShare))) {
                renderContext.SfxMissing = true;
                throw new InvalidDataException("offline FMOD SFX rendering produced no samples");
            } else if (!SidecarHasAudio(sidecar)) {
                // The renderer reports success for a silent mix (it only needs to write
                // frames). A silent SFX sidecar means every recorded start was outside the
                // retained clip windows or the journal never captured one.
                renderContext.SfxMissing = true;
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/EventReplay",
                    $"SFX journal {Path.GetFileName(journal)} replayed as silence; "
                    + "the exported video will have music without gameplay sound effects");
            }
            string musicSidecar = Path.ChangeExtension(sidecar, "bgmchunks");
            if (hasMusicJournal && !MusicEventReplayRenderer.RenderToSidecar(
                    musicJournal, musicSidecar, clips, renderContext.ReconstructBgm,
                    progress => renderContext.ReportAudio(musicBase + progress * musicShare)))
                throw new InvalidDataException("offline FMOD music rendering produced no samples");
            renderContext.EndAudio();
            return 0;
        } catch (Exception exception) {
            if (context != IntPtr.Zero && GCHandle.FromIntPtr(context).Target is SfxRenderContext renderContext) {
                renderContext.Error = exception;
                renderContext.SfxMissing = true;
                renderContext.EndAudio();
            }
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/EventReplay");
            return 1;
        }
    }

    private static byte[] ReadNativeBytes(IntPtr pointer, int length) {
        byte[] bytes = new byte[length];
        if (length != 0) Marshal.Copy(pointer, bytes, 0, length);
        return bytes;
    }

    /// <summary>True when a rendered sidecar contains at least one non-zero sample.</summary>
    private static bool SidecarHasAudio(string path) {
        try {
            using FileStream stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream);
            if (stream.Length < 8 || new string(reader.ReadChars(8)) != "MQOLAUD1") return false;
            while (stream.Position + 24 <= stream.Length) {
                _ = reader.ReadUInt64(); _ = reader.ReadInt32();
                _ = reader.ReadUInt16(); _ = reader.ReadUInt16();
                _ = reader.ReadUInt32();
                uint count = reader.ReadUInt32();
                long bytes = (long)count * sizeof(float);
                if (bytes < 0 || stream.Position + bytes > stream.Length) return false;
                for (uint index = 0; index < count; index++) {
                    if (Math.Abs(reader.ReadSingle()) > 1e-4f) return true;
                }
            }
            return false;
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/EventReplay");
            return false;
        }
    }

    private static void ReportFinalizeProgress(float value, IntPtr context) {
        if (context == IntPtr.Zero) return;
        try {
            if (GCHandle.FromIntPtr(context).Target is FinalizeProgressContext progress) {
                progress.Native(Math.Clamp(value, 0f, 1f));
            }
        } catch (Exception exception) {
            Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder",
                $"Cannot report finalization progress: {exception.Message}");
        }
    }
}
