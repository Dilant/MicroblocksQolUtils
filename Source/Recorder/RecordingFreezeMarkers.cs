namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>
/// Frozen-video windows observed while capturing, instead of decoding the whole
/// recording again at export time.
///
/// A gap between two presented source frames is the only thing that makes the
/// recording itself frozen, so the criterion is the one the finalizer used to apply
/// after the fact. Measuring it here buys two things a post-hoc scan cannot have: the
/// room the gap happened in, and therefore that room's music policy. Rhythm rooms must
/// keep their original video/music phase, so their frozen spans are dropped instead of
/// cut — the scan could only remove them everywhere.
/// </summary>
internal sealed class RecordingFreezeMarkers {
    /// <summary>Suffix of the sidecar written next to the recording; the finalizer consumes it.</summary>
    internal const string Extension = ".freeze.jsonl";

    /// <summary>A gap no longer than this is ordinary frame pacing, never a freeze.
    /// Keep in sync with FREEZE_GAP_MULTIPLIER in Native/src/finalizer.rs.</summary>
    private const double GapMultiplier = 1.5;

    internal sealed record Marker(double StartSeconds, double EndSeconds, string Room,
        string Reason, bool RhythmSensitive);

    private readonly int fps;
    private readonly List<Marker> markers = [];
    private ulong previous;
    private bool observed;

    internal RecordingFreezeMarkers(int fps) => this.fps = Math.Max(1, fps);

    internal IReadOnlyList<Marker> Markers => markers;

    internal static string PathFor(string recordingPath) => recordingPath + Extension;

    /// <summary>Called from the capture subscription for every accepted source frame.
    /// The context is only queried when a gap actually becomes a marker.</summary>
    internal void Observe(ulong timestampNanos, double timelineSeconds,
        Func<(string Room, bool RhythmSensitive, string Reason)> context) {
        if (!observed) {
            observed = true;
            previous = timestampNanos;
            return;
        }
        if (timestampNanos <= previous) return;
        double frame = 1d / fps;
        double gap = (timestampNanos - previous) / 1_000_000_000d;
        previous = timestampNanos;
        if (gap <= frame * GapMultiplier) return;
        // The frozen span starts at the first frame that should have arrived after the
        // last real one, and ends where presentation resumed.
        double start = Math.Max(0d, timelineSeconds - gap + frame);
        if (timelineSeconds <= start) return;
        var (room, rhythmSensitive, reason) = context();
        markers.Add(new Marker(Math.Round(start, 6), Math.Round(timelineSeconds, 6), room,
            reason, rhythmSensitive));
    }

    /// <summary>Returns null when the marker file is missing or any line is malformed;
    /// an empty list is authoritative (nothing was frozen).</summary>
    internal static IReadOnlyList<Marker>? Read(string recordingPath) {
        string path = PathFor(recordingPath);
        if (!File.Exists(path)) return null;
        List<Marker> result = [];
        foreach (string line in File.ReadLines(path)) {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try {
                Marker? marker = System.Text.Json.JsonSerializer.Deserialize<Marker>(line);
                if (marker is null || marker.EndSeconds <= marker.StartSeconds) return null;
                result.Add(marker);
            } catch (Exception exception) {
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/FreezeMarkers",
                    $"Ignoring unreadable freeze markers: {exception.Message}");
                return null;
            }
        }
        return result;
    }

    internal void Write(string recordingPath) {
        string path = PathFor(recordingPath);
        string temp = path + ".tmp";
        try {
            using (StreamWriter writer = new(temp, append: false))
                foreach (Marker marker in markers)
                    writer.WriteLine(System.Text.Json.JsonSerializer.Serialize(marker));
            File.Move(temp, path, overwrite: true);
        } catch (Exception exception) {
            // A missing marker file only costs the legacy whole-file scan at export.
            try { File.Delete(temp); } catch { }
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/FreezeMarkers");
        }
    }

    /// <summary>
    /// Removes every window that overlaps a rhythm-sensitive clip. Those rooms always
    /// keep the live audio/video phase, so cutting a frozen span there would break the
    /// one thing the exception exists to protect.
    /// </summary>
    internal static IReadOnlyList<(double Start, double End)> ForExport(
        IReadOnlyList<Marker> markers, IReadOnlyList<RecordingClip> clips) {
        List<(double Start, double End)> windows = [];
        List<RecordingClip> rhythm = clips.Where(clip => clip.RhythmSensitive).ToList();
        foreach (Marker marker in markers) {
            if (marker.RhythmSensitive) continue;
            List<(double Start, double End)> pending = [(marker.StartSeconds, marker.EndSeconds)];
            foreach (RecordingClip clip in rhythm) {
                double clipStart = clip.StartSeconds;
                double clipEnd = clip.StartSeconds + clip.DurationSeconds;
                List<(double Start, double End)> next = [];
                foreach ((double start, double end) in pending) {
                    if (clipEnd <= start || clipStart >= end) {
                        next.Add((start, end));
                        continue;
                    }
                    if (clipStart > start) next.Add((start, clipStart));
                    if (clipEnd < end) next.Add((clipEnd, end));
                }
                pending = next;
            }
            windows.AddRange(pending.Where(window => window.End > window.Start));
        }
        windows.Sort((left, right) => left.Start.CompareTo(right.Start));
        return windows;
    }
}
