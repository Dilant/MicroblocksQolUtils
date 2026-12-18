using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Description of a full-recording source under .working that has not been exported yet.
/// Written when the recording starts, refreshed on every checkpoint and sealed with the final
/// timeline when the source stops. It lives next to the source as <c>*.mkv.recovery.json</c>.</summary>
internal sealed class RecordingManifest {
    public int Version { get; set; } = 2;
    /// <summary>Last known media position; recovery fallback for a crash that never sealed a timeline.</summary>
    public double Seconds { get; set; }
    /// <summary>"auto" for automatic recordings, "full" for manual ones.</summary>
    public string Kind { get; set; } = "full";
    /// <summary>Destination MP4. Stable across retries, so an export interrupted after the
    /// MP4 was written stays idempotent.</summary>
    public string Output { get; set; } = "";
    public long CreatedAtUnixMs { get; set; }
    /// <summary>True once the timeline below is complete (a clean stop); false after a crash.</summary>
    public bool Sealed { get; set; }
    public bool Unedited { get; set; }
    public bool ReconstructBgm { get; set; }
    public bool RemoveFreezeFrames { get; set; }
    public int FrameRate { get; set; } = 60;
    public int BitrateKbps { get; set; } = 12000;
    public string Encoder { get; set; } = "auto";
    public string BgmEventMapFile { get; set; } = "";
    public RecordingClip[]? Clips { get; set; }

    public bool Automatic => string.Equals(Kind, "auto", StringComparison.OrdinalIgnoreCase);

    public RecordingExportOptions ExportOptions() => new(Encoder, BitrateKbps, FrameRate, BgmEventMapFile);
}

/// <summary>Export-time settings captured with the manifest instead of read back from the live settings.</summary>
internal sealed record RecordingExportOptions(string Encoder, int BitrateKbps, int FrameRate, string BgmEventMapFile) {
    public static RecordingExportOptions FromSettings() => new(
        MicroblocksQolUtilsModule.Settings.RecordingEncoder,
        MicroblocksQolUtilsModule.Settings.RecordingBitrateKbps,
        MicroblocksQolUtilsModule.Settings.RecordingFrameRate,
        MicroblocksQolUtilsModule.Settings.BgmEventMapFile
    );
}

internal sealed record PendingRecording(string Source, RecordingManifest Manifest);

/// <summary>Owns the manifests of full recordings that await export. Death replays never get one:
/// they are either exported right away or discarded with their source.</summary>
internal static class RecordingPending {
    private static readonly ConcurrentDictionary<string, RecordingManifest> Live = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    internal const string ManifestExtension = ".recovery.json";
    internal static readonly string[] SidecarSuffixes = [
        ".sfxchunks", ".bgmchunks", ".sfxevents", ".music.jsonl", ".capture.json",
        RecordingFreezeMarkers.Extension, ManifestExtension, ManifestExtension + ".new"
    ];

    internal static string ManifestPath(string source) => source + ManifestExtension;
    internal static string ManifestTempPath(string source) => ManifestPath(source) + ".new";
    internal static bool IsActive(string source) => Live.ContainsKey(Path.GetFullPath(source));

    internal static void Register(string source, RecordingManifest manifest) {
        string key = Path.GetFullPath(source);
        manifest.Version = 2;
        Live[key] = manifest;
        lock (manifest) Write(key, manifest);
    }

    private static bool TryGetLive(string source, out RecordingManifest? manifest) =>
        Live.TryGetValue(Path.GetFullPath(source), out manifest);

    internal static string? OutputFor(string source) =>
        TryGetLive(source, out RecordingManifest? manifest) ? manifest!.Output : null;

    internal static long CreatedAtUnixMs(string source) =>
        TryGetLive(source, out RecordingManifest? manifest) ? manifest!.CreatedAtUnixMs : 0;

    /// <summary>Refresh the recoverable position. Called once per second while the source runs.</summary>
    internal static void Checkpoint(string source, double seconds) {
        string key = Path.GetFullPath(source);
        if (!Live.TryGetValue(key, out RecordingManifest? manifest)) return;
        lock (manifest) {
            // Discard may have removed the live entry while this checkpoint waited for the lock.
            if (!Live.TryGetValue(key, out RecordingManifest? current) || !ReferenceEquals(current, manifest)) return;
            if (double.IsFinite(seconds) && seconds > manifest.Seconds) manifest.Seconds = seconds;
            Write(key, manifest);
        }
    }

    /// <summary>Mark the timeline complete (clean stop). The manifest is written before the
    /// capture stops, so an interrupted stop still leaves the full timeline recoverable.</summary>
    internal static void Seal(string source, IReadOnlyList<RecordingClip> clips, string output, bool unedited,
        bool reconstructBgm, bool removeFreezeFrames, RecordingExportOptions options) {
        string key = Path.GetFullPath(source);
        RecordingManifest manifest = Live.GetOrAdd(key, _ => new RecordingManifest());
        lock (manifest) {
            if (output.Length > 0) manifest.Output = output;
            manifest.Version = 2;
            manifest.Sealed = true;
            manifest.Unedited = unedited;
            manifest.ReconstructBgm = reconstructBgm;
            manifest.RemoveFreezeFrames = removeFreezeFrames;
            manifest.Clips = [.. clips];
            manifest.Encoder = options.Encoder;
            manifest.BitrateKbps = options.BitrateKbps;
            manifest.FrameRate = options.FrameRate;
            manifest.BgmEventMapFile = options.BgmEventMapFile;
            foreach (RecordingClip clip in clips)
                manifest.Seconds = Math.Max(manifest.Seconds, clip.StartSeconds + clip.DurationSeconds);
            Write(key, manifest);
        }
    }

    /// <summary>Drop a live recording's manifest without keeping the source (explicit discard).</summary>
    internal static void Discard(string source) {
        string key = Path.GetFullPath(source);
        Live.TryRemove(key, out _);
        DeleteManifestFiles(key);
    }

    /// <summary>The capture stopped draining; the manifest now belongs to the pending export scan.</summary>
    internal static void Release(string source) => Live.TryRemove(Path.GetFullPath(source), out _);

    internal static bool TryGet(string root, string source, out RecordingManifest? manifest) {
        string key = Path.GetFullPath(source);
        if (!IsUnderWorking(root, key)) {
            manifest = null;
            return false;
        }
        if (Live.TryGetValue(key, out manifest)) return true;
        if (!TryRead(ManifestPath(key), out manifest)) return false;
        Normalize(root, key, manifest!);
        return true;
    }

    private static bool IsUnderWorking(string root, string source) {
        string working = Path.GetFullPath(Path.Combine(root, ".working"))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return source.StartsWith(working, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Every sealed or crash-interrupted full recording whose source still exists on disk.</summary>
    internal static IReadOnlyList<PendingRecording> List(string root) {
        List<PendingRecording> result = [];
        string working = Path.Combine(root, ".working");
        if (!Directory.Exists(working)) return result;
        try {
            foreach (string path in Directory.EnumerateFiles(working, "*.mkv" + ManifestExtension, SearchOption.AllDirectories)) {
                string source = Path.GetFullPath(path[..^ManifestExtension.Length]);
                if (Live.ContainsKey(source) || !File.Exists(source)) continue;
                if (!TryRead(path, out RecordingManifest? manifest) || manifest is null) continue;
                Normalize(root, source, manifest);
                if (manifest.Clips is not { Length: > 0 } && manifest.Seconds <= 0) continue;
                result.Add(new PendingRecording(source, manifest));
            }
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/PendingScan");
        }
        return result;
    }

    /// <summary>Delete the source, its sidecars and its manifest.</summary>
    internal static void Delete(string source) {
        Live.TryRemove(Path.GetFullPath(source), out _);
        foreach (string file in SourceFiles(source))
            try { File.Delete(file); } catch { }
    }

    internal static string[] SourceFiles(string source) =>
        [source, .. SidecarSuffixes.Select(suffix => source + suffix)];

    private static void Normalize(string root, string source, RecordingManifest manifest) {
        if (manifest.Output.Length == 0)
            manifest.Output = Path.GetFullPath(Path.Combine(root, "full", "recovered",
                Path.GetFileNameWithoutExtension(source) + ".mp4"));
        if (manifest.CreatedAtUnixMs <= 0) manifest.CreatedAtUnixMs = RecordedStartUnixMs(source);
        if (manifest.Version >= 2) return;
        // Version 1 only stored the recoverable position; it was always an interrupted recording.
        manifest.Version = 2;
        manifest.Kind = "full";
        manifest.Unedited = true;
        manifest.ReconstructBgm = false;
        manifest.RemoveFreezeFrames = false;
        manifest.Sealed = false;
        manifest.Clips = null;
        if (manifest.FrameRate <= 0) manifest.FrameRate = 60;
        if (manifest.BitrateKbps <= 0) manifest.BitrateKbps = 12000;
        if (manifest.Encoder.Length == 0) manifest.Encoder = "auto";
    }

    private static long RecordedStartUnixMs(string source) {
        string stem = Path.GetFileNameWithoutExtension(source);
        int separator = stem.IndexOf('-');
        if (separator >= 0 && separator + 20 <= stem.Length
            && DateTime.TryParseExact(stem.AsSpan(separator + 1, 19), "yyyyMMdd-HHmmss-fff",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out DateTime start))
            return new DateTimeOffset(start).ToUnixTimeMilliseconds();
        return new DateTimeOffset(File.Exists(source) ? File.GetLastWriteTimeUtc(source) : DateTime.UtcNow)
            .ToUnixTimeMilliseconds();
    }

    private static bool TryRead(string path, out RecordingManifest? manifest) {
        manifest = null;
        try {
            if (!File.Exists(path)) return false;
            manifest = JsonSerializer.Deserialize<RecordingManifest>(File.ReadAllText(path), JsonOptions);
            if (manifest is null) return false;
            if (manifest.Version > 2) { manifest = null; return false; }
            if (!double.IsFinite(manifest.Seconds) || manifest.Seconds < 0) manifest.Seconds = 0;
            if (manifest.Clips is not null && manifest.Clips.Any(clip => !double.IsFinite(clip.DurationSeconds)))
                manifest.Clips = null;
            return true;
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/RecoveryScan");
            manifest = null;
            return false;
        }
    }

    private static void Write(string source, RecordingManifest manifest) {
        string path = ManifestPath(source);
        string temporary = ManifestTempPath(source);
        try {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(manifest));
            File.Move(temporary, path, overwrite: true);
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/RecoveryCheckpoint");
        }
    }

    private static void DeleteManifestFiles(string source) {
        foreach (string file in new[] { ManifestPath(source), ManifestTempPath(source) })
            try { File.Delete(file); } catch { }
    }
}
