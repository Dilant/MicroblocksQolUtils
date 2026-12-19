using System.Runtime.InteropServices;

namespace Celeste.Mod.MicroblocksQolUtils;

internal static partial class AudioEventReplayRenderer {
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
