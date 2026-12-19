using System.Diagnostics;

namespace Celeste.Mod.MicroblocksQolUtils;

internal enum RecordingLibraryKind {
    DeathReplay,
    Full,
    Automatic
}

internal readonly record struct RecordingLibraryEntry(
    string Path,
    string FileName,
    string RelativeDirectory,
    DateTime ModifiedAt,
    long SizeBytes,
    RecordingLibraryKind Kind,
    /// <summary>Source still under .working: the row waits for an explicit export.</summary>
    bool Pending = false,
    /// <summary>Recording source of a pending row; empty for finished MP4 files.</summary>
    string Source = "",
    /// <summary>Pending row that came from an interrupted recording (no sealed timeline).</summary>
    bool Recovered = false
);

internal static class RecordingLibrary {
    // Leftovers are only removed once they are clearly abandoned: an export that is
    // still starting up must never lose its scratch files.
    private static readonly TimeSpan WorkingArtifactAge = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OrphanAge = TimeSpan.FromHours(1);
    private static readonly string[] WorkingOutputSuffixes = [
        ".working.mp4", ".working.video.mp4", ".working.audio.m4a", ".working.mix.f32"
    ];

    public static IReadOnlyList<RecordingLibraryEntry> Scan() {
        string root = AutoRecorder.RecordingRoot;
        Dictionary<string, RecordingLibraryEntry> entries = new(StringComparer.OrdinalIgnoreCase);
        // The final MP4 does not exist until native encoding and muxing finish.
        // Use the job's stable destination from the start, never its temporary files.
        foreach (var output in AutoRecorder.FinalizingOutputs) {
            if (!IsSafeRecording(output.Path)) continue;
            entries[output.Path] = new RecordingLibraryEntry(
                output.Path,
                Path.GetFileName(output.Path),
                RelativeDirectory(root, Path.GetDirectoryName(output.Path)),
                output.StartedAt,
                0,
                KindOf(root, output.Path)
            );
        }

        try {
            if (Directory.Exists(root)) {
                foreach (string path in Directory.EnumerateFiles(root, "*.mp4", SearchOption.AllDirectories)) {
                    FileInfo file = new(path);
                    if (IsWorkingFile(root, path) || entries.ContainsKey(file.FullName)) continue;
                    try {
                        entries[file.FullName] = new RecordingLibraryEntry(
                            file.FullName, file.Name, RelativeDirectory(root, file.DirectoryName),
                            file.LastWriteTime, file.Length, KindOf(root, file.FullName)
                        );
                    } catch (FileNotFoundException) {
                        // Finalization/retention can rename or remove a file during a refresh.
                    }
                }
            }
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/Library");
        }

        // Recording sources that stopped but were not exported yet (a clean level exit,
        // or a crash that left a manifest behind) are listed as pending rows.
        try {
            foreach (PendingRecording pending in RecordingPending.List(root)) {
                RecordingManifest manifest = pending.Manifest;
                if (manifest.Output.Length == 0) continue;
                string output = Path.GetFullPath(manifest.Output);
                if (!IsSafeRecording(output) || entries.ContainsKey(output)) continue;
                FileInfo source = new(pending.Source);
                entries[output] = new RecordingLibraryEntry(
                    output,
                    Path.GetFileName(output),
                    RelativeDirectory(root, Path.GetDirectoryName(output)),
                    DateTimeOffset.FromUnixTimeMilliseconds(manifest.CreatedAtUnixMs).LocalDateTime,
                    source.Length,
                    KindOf(root, output),
                    Pending: true,
                    Source: pending.Source,
                    Recovered: !manifest.Sealed
                );
            }
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/Library");
        }
        return entries.Values.OrderByDescending(entry => entry.ModifiedAt).ToArray();
    }

    public static bool OpenFolder(out string error) {
        try {
            string root = AutoRecorder.RecordingRoot;
            Directory.CreateDirectory(root);
            OpenShell(root);
            error = "";
            return true;
        } catch (Exception exception) {
            error = exception.Message;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/OpenFolder");
            return false;
        }
    }

    public static bool OpenRecording(string path, out string error) {
        try {
            if (AutoRecorder.TryGetFinalizationProgress(path, out _, out _)) {
                error = "录像仍在生成中";
                return false;
            }
            if (!IsSafeRecording(path) || !File.Exists(path)) {
                error = "录像文件不存在";
                return false;
            }
            OpenShell(path);
            error = "";
            return true;
        } catch (Exception exception) {
            error = exception.Message;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/OpenFile");
            return false;
        }
    }

    public static bool DeleteRecording(string path, out string error) {
        try {
            if (AutoRecorder.TryGetFinalizationProgress(path, out _, out _)) {
                error = "录像仍在生成中";
                return false;
            }
            if (!IsSafeRecording(path)) {
                error = "录像路径不在当前输出目录中";
                return false;
            }
            if (File.Exists(path)) File.Delete(path);
            TryDelete(path + ".timeline.json");
            error = "";
            return true;
        } catch (Exception exception) {
            error = exception.Message;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/DeleteFile");
            return false;
        }
    }

    /// <summary>Delete a pending recording together with its source, sidecars and manifest.</summary>
    public static bool DeletePending(string source, out string error) {
        try {
            if (RecordingPending.IsActive(source)) {
                error = "录像仍在录制或收尾中";
                return false;
            }
            if (!RecordingPending.TryGet(AutoRecorder.RecordingRoot, source, out RecordingManifest? manifest)
                || manifest is null) {
                error = "未找到待导出的录像";
                return false;
            }
            if (AutoRecorder.TryGetFinalizationProgress(manifest.Output, out _, out _)) {
                error = "录像仍在导出中";
                return false;
            }
            RecordingPending.Delete(source);
            error = "";
            return true;
        } catch (Exception exception) {
            error = exception.Message;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/DeletePending");
            return false;
        }
    }

    /// <summary>Remove the native finalizer's scratch files for an output that failed.</summary>
    internal static void DeleteFinalizerArtifacts(string output) {
        string directory = Path.GetDirectoryName(output) ?? "";
        string stem = Path.GetFileNameWithoutExtension(output);
        foreach (string suffix in WorkingOutputSuffixes) {
            try { File.Delete(Path.Combine(directory, stem + suffix)); } catch { }
        }
    }

    /// <summary>Startup cleanup: scratch files of interrupted exports and sources whose
    /// manifest is gone (or manifests whose source is gone) from an earlier process.</summary>
    internal static int PruneArtifacts(string root) {
        if (!Directory.Exists(root)) return 0;
        int deleted = 0;
        DateTime now = DateTime.UtcNow;
        try {
            foreach (string path in Directory.EnumerateFiles(root, "*.working.*", SearchOption.AllDirectories)) {
                if (OutputForArtifact(path) is not { } output) continue;
                if (AutoRecorder.TryGetFinalizationProgress(output, out _, out _)) continue;
                try {
                    if (now - File.GetLastWriteTimeUtc(path) < WorkingArtifactAge) continue;
                    File.Delete(path);
                    deleted++;
                } catch { }
            }
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/PruneArtifacts");
        }
        try {
            string working = Path.Combine(root, ".working");
            if (Directory.Exists(working)) {
                Dictionary<string, List<string>> groups = new(StringComparer.OrdinalIgnoreCase);
                foreach (string path in Directory.EnumerateFiles(working, "*", SearchOption.AllDirectories)) {
                    if (SourceOfWorkingFile(path) is not { } source) continue;
                    if (!groups.TryGetValue(source, out List<string>? files)) groups[source] = files = [];
                    files.Add(path);
                }
                foreach (var (source, files) in groups) {
                    if (RecordingPending.IsActive(source)) continue;
                    bool completedStale = false;
                    if (File.Exists(source) && File.Exists(RecordingPending.ManifestPath(source))) {
                        RecordingPending.TryGet(root, source, out RecordingManifest? manifest);
                        if (manifest is not null) {
                            if (manifest.Output.Length > 0
                                && AutoRecorder.TryGetFinalizationProgress(
                                    manifest.Output, out _, out _)) {
                                continue;
                            }
                            bool exportable = manifest.Clips is { Length: > 0 } || manifest.Seconds > 0;
                            completedStale = manifest.Output.Length > 0 && File.Exists(manifest.Output)
                                && File.Exists(manifest.Output + ".timeline.json");
                            if (exportable && !completedStale) continue;
                        }
                    }
                    DateTime newest = DateTime.MinValue;
                    foreach (string file in files) {
                        try {
                            DateTime stamp = File.GetLastWriteTimeUtc(file);
                            if (stamp > newest) newest = stamp;
                        } catch { }
                    }
                    // An export that already produced its MP4 and timeline can drop its source
                    // immediately; corrupt or zero-progress manifests only once abandoned.
                    if (!completedStale && (newest == DateTime.MinValue || now - newest < OrphanAge)) continue;
                    foreach (string file in files) {
                        try { File.Delete(file); deleted++; } catch { }
                    }
                }
            }
        } catch (Exception exception) {
            Logger.LogDetailed(exception, "MicroblocksQolUtils/Recorder/PruneArtifacts");
        }
        return deleted;
    }

    private static string? OutputForArtifact(string path) =>
        MatchSuffix(path, WorkingOutputSuffixes) is { } suffix ? path[..^suffix.Length] + ".mp4" : null;

    private static string? SourceOfWorkingFile(string path) {
        if (path.EndsWith(".mkv", StringComparison.OrdinalIgnoreCase)) return path;
        return MatchSuffix(path, RecordingPending.SidecarSuffixes) is { } suffix
            ? path[..^suffix.Length] : null;
    }

    private static string? MatchSuffix(string value, string[] suffixes) {
        foreach (string suffix in suffixes)
            if (value.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return suffix;
        return null;
    }

    private static void OpenShell(string path) {
        Process.Start(new ProcessStartInfo {
            FileName = path,
            UseShellExecute = true
        });
    }

    private static bool IsSafeRecording(string path) {
        if (!string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase)) return false;
        string root = Path.GetFullPath(AutoRecorder.RecordingRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        string fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase) && !IsWorkingFile(root, fullPath);
    }

    private static bool IsWorkingFile(string root, string path) {
        string name = Path.GetFileName(path);
        return IsUnderDirectory(path, Path.Combine(root, ".working"))
            || MatchSuffix(name, WorkingOutputSuffixes) is not null;
    }

    internal static RecordingLibraryKind KindOf(string root, string path) {
        return IsUnderDirectory(path, Path.Combine(root, "deaths"))
            ? RecordingLibraryKind.DeathReplay
            : IsUnderDirectory(path, Path.Combine(root, "auto"))
                ? RecordingLibraryKind.Automatic
                : RecordingLibraryKind.Full;
    }

    private static bool IsUnderDirectory(string path, string directory) {
        string fullDirectory = Path.GetFullPath(directory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(fullDirectory, StringComparison.OrdinalIgnoreCase);
    }

    private static string RelativeDirectory(string root, string? directory) {
        if (string.IsNullOrWhiteSpace(directory)) return "输出目录";
        string relative = Path.GetRelativePath(root, directory);
        return relative == "." ? "输出目录" : relative;
    }

    private static void TryDelete(string path) {
        try { File.Delete(path); } catch { }
    }
}
