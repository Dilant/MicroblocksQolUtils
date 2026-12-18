using System.Text.Json;

namespace Celeste.Mod.MicroblocksQolUtils;

internal static class MusicEventReplayRenderer {
    /// <summary>Length of the parameter ramp that bridges a cut in continuous music.</summary>
    internal const double SeamRampSeconds = 0.12;
    private const int SeamRampSteps = 6;

    private sealed record Row(double Time, string Kind, string Track, string Event,
        int Timeline, bool Paused, string PlaybackState, Dictionary<string, float> Parameters);
    private sealed class TrackState {
        internal string Event = "";
        internal ulong Id;
        internal Dictionary<string, float> Parameters = new(StringComparer.Ordinal);
        internal bool Paused;
    }

    internal static bool RenderToSidecar(string journalPath, string sidecarPath,
        IReadOnlyList<RecordingClip> clips, bool reconstruct, Action<double>? progress = null) {
        if (clips.Count == 0) return false;
        List<AudioCommand> commands = Plan(journalPath, clips, reconstruct);
        return AudioEventReplayRenderer.RenderCommandsToSidecar(commands, sidecarPath,
            clips.Sum(clip => clip.DurationSeconds), progress);
    }

    internal static List<AudioCommand> Plan(string journalPath,
        IReadOnlyList<RecordingClip> clips, bool reconstruct) =>
        BuildCommands(Read(journalPath), clips, reconstruct);

    private static List<Row> Read(string path) {
        List<Row> rows = [];
        bool header = false, complete = false;
        using (JournalLineReader reader = new(path)) {
            while (reader.TryNext(out JsonDocument? document)) {
                using JsonDocument json = document!;
                JsonElement row = json.RootElement;
                string? type = row.TryGetProperty("type", out JsonElement kind) ? kind.GetString() : null;
                if (type == "header") {
                    if (header || row.GetProperty("version").GetInt32() != 1)
                        throw new InvalidDataException("Unsupported music journal header");
                    header = true;
                    continue;
                }
                if (!header) {
                    reader.MarkIncomplete();
                    break;
                }
                if (type == "end") {
                    complete = true;
                    if (!row.GetProperty("complete").GetBoolean()) reader.MarkIncomplete();
                    break;
                }
                if (type != "event") {
                    reader.MarkIncomplete();
                    break;
                }
                try {
                    Dictionary<string, float> parameters = [];
                    if (row.TryGetProperty("parameters", out JsonElement values)
                        && values.ValueKind == JsonValueKind.Object)
                        foreach (JsonProperty value in values.EnumerateObject())
                            if (value.Value.TryGetSingle(out float number)) parameters[value.Name] = number;
                    rows.Add(new(
                        row.GetProperty("time_nanos").GetUInt64() / 1_000_000_000d,
                        row.GetProperty("kind").GetString() ?? "snapshot",
                        row.GetProperty("track").GetString() ?? "main",
                        row.GetProperty("event").GetString() ?? "",
                        row.GetProperty("timeline_milliseconds").GetInt32(),
                        row.GetProperty("paused").GetBoolean(),
                        row.GetProperty("playback_state").GetString() ?? "STOPPED",
                        parameters));
                } catch (Exception exception) when (exception is InvalidOperationException
                    or KeyNotFoundException or FormatException or JsonException) {
                    reader.MarkIncomplete();
                    break;
                }
            }
            if (!header || !complete || reader.Incomplete)
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/EventReplay",
                    $"Music journal {Path.GetFileName(path)} is incomplete (interrupted capture); replaying {rows.Count} row(s)");
        }
        return rows.OrderBy(row => row.Time).ToList();
    }

    private static List<AudioCommand> BuildCommands(List<Row> rows,
        IReadOnlyList<RecordingClip> clips, bool reconstruct) {
        List<AudioCommand> result = [];
        Dictionary<string, TrackState> tracks = new(StringComparer.Ordinal);
        ulong nextId = 1_000_000;
        double output = 0;
        // Carry every track the journal holds, including standalone music and snapshots.
        string[] trackNames = rows.Select(row => row.Track)
            .Concat(["main", "alt"]).Distinct().ToArray();
        foreach (RecordingClip clip in clips) {
            double start = clip.StartSeconds, end = start + clip.DurationSeconds;
            // Only main/alt follow the room phase; other tracks restart on their own rows.
            bool clipFollowsVideo = !reconstruct || clip.BgmFollowsVideo;
            // A short clip must not spread its seam ramp past its own end.
            double seam = Math.Min(SeamRampSeconds, clip.DurationSeconds);
            foreach (string track in trackNames) {
                bool forceSync = clipFollowsVideo && track is "main" or "alt";
                TrackState state = tracks.GetValueOrDefault(track) ?? new();
                Row? initial = rows.LastOrDefault(row => row.Track == track && row.Time <= start);
                ApplyInitial(initial, state, start, output, forceSync, seam, ref nextId, result);
                tracks[track] = state;
            }
            foreach (Row row in rows.Where(row => row.Time > start && row.Time < end)) {
                TrackState state = tracks.GetValueOrDefault(row.Track) ?? new();
                ApplyRow(row, state, output + row.Time - start, ref nextId, result);
                tracks[row.Track] = state;
            }
            output += clip.DurationSeconds;
        }
        return result.OrderBy(command => command.TimestampNanos).ToList();
    }

    private static void ApplyInitial(Row? row, TrackState state, double sourceStart, double output,
        bool forceSync, double seamSeconds, ref ulong nextId, List<AudioCommand> result) {
        if (row is null || string.IsNullOrWhiteSpace(row.Event)
            || (row.Kind != "start" && row.PlaybackState is "STOPPED" or "STOPPING")) {
            if (state.Event.Length != 0) Stop(state, output, result);
            return;
        }
        if (state.Event.Length != 0
            && (forceSync || !string.Equals(state.Event, row.Event, StringComparison.Ordinal)))
            Stop(state, output, result);
        if (state.Event.Length == 0) {
            state.Event = row.Event; state.Id = nextId++;
            state.Parameters = new(row.Parameters, StringComparer.Ordinal);
            state.Paused = row.Paused;
            int timeline = row.Timeline + (row.Paused ? 0 : (int)Math.Max(0, (sourceStart - row.Time) * 1000));
            result.Add(Command(output, state.Id, state.Event, "start", state, timeline, row.Paused));
        } else {
            // Section changes are discrete and phase-sensitive: resync instead of ramping.
            if (SectionChanged(state, row.Parameters))
                result.Add(Command(output, state.Id, state.Event, "setTimelinePosition", state,
                    value: row.Timeline
                        + (row.Paused ? 0 : (int)Math.Max(0, (sourceStart - row.Time) * 1000))));
            foreach (var pair in row.Parameters) {
                if (IsDiscreteParameter(pair.Key)) SetParameter(state, output, pair.Key, pair.Value, result);
                else SetParameterAcrossSeam(state, output, pair.Key, pair.Value, forceSync, seamSeconds, result);
            }
            if (state.Paused != row.Paused) {
                state.Paused = row.Paused;
                result.Add(Command(output, state.Id, state.Event, "setPaused", state,
                    value: row.Paused ? 1 : 0));
            }
        }
    }

    /// <summary>
    /// Continues one music track across a cut. Rows that fell inside the removed
    /// interval are not replayed, so the parameter value of this clip's start is a jump
    /// from whatever the previous clip ended with. A short ramp there is what keeps a
    /// cut from snapping audible layers (progress/fade/escape) in the exported mix.
    /// Rhythm rooms and the live-mix mode stay unramped: their phase is the source's.
    /// </summary>
    private static void SetParameterAcrossSeam(TrackState state, double output,
        string name, float value, bool forceSync, double seamSeconds, List<AudioCommand> result) {
        if (forceSync || seamSeconds <= 0 || !state.Parameters.TryGetValue(name, out float previous)
            || Math.Abs(previous - value) < 1e-4f) {
            SetParameter(state, output, name, value, result);
            return;
        }
        for (int step = 1; step <= SeamRampSteps; step++) {
            float sample = step == SeamRampSteps
                ? value
                : previous + (value - previous) * step / SeamRampSteps;
            SetParameter(state, output + seamSeconds * step / SeamRampSteps, name, sample, result);
        }
    }

    private static void ApplyRow(Row row, TrackState state, double output,
        ref ulong nextId, List<AudioCommand> result) {
        // A newly assigned instance can still report STOPPED until Studio consumes
        // start(). Its later playback notification must establish the track too.
        if (row.Kind is "start" or "switch" or "snapshot"
            || (row.Kind == "playback" && state.Event.Length == 0
                && row.PlaybackState is "STARTING" or "PLAYING" or "SUSTAINING")) {
            if (string.IsNullOrWhiteSpace(row.Event)
                || (row.Kind != "start" && row.PlaybackState is "STOPPED" or "STOPPING")) {
                if (state.Event.Length != 0) Stop(state, output, result);
                return;
            }
            if (state.Event.Length != 0) Stop(state, output, result);
            state.Event = row.Event; state.Id = nextId++;
            state.Parameters = new(row.Parameters, StringComparer.Ordinal);
            state.Paused = row.Paused;
            result.Add(Command(output, state.Id, state.Event, "start", state, row.Timeline, row.Paused));
        } else if (row.Kind.StartsWith("stop", StringComparison.Ordinal)) {
            if (state.Event.Length != 0) Stop(state, output, result);
        } else if (row.Kind is "pause" or "resume") {
            state.Paused = row.Paused;
            if (state.Event.Length != 0)
                result.Add(Command(output, state.Id, state.Event, "setPaused", state,
                    value: row.Paused ? 1 : 0));
        } else if (row.Kind == "seek") {
            if (state.Event.Length != 0)
                result.Add(Command(output, state.Id, state.Event, "setTimelinePosition", state,
                    value: row.Timeline));
        } else if (row.Kind == "parameter") {
            if (state.Event.Length != 0 && SectionChanged(state, row.Parameters))
                result.Add(Command(output, state.Id, state.Event, "setTimelinePosition", state,
                    value: row.Timeline));
            foreach (var pair in row.Parameters)
                SetParameter(state, output, pair.Key, pair.Value, result);
        }
    }

    /// <summary>Selects a musical arrangement; not a continuous mix value.</summary>
    private const string SectionParameter = "progress";

    private static bool IsSectionParameter(string name) =>
        string.Equals(name, SectionParameter, StringComparison.Ordinal);

    /// <summary>Beat counters and section choices must be set, not ramped.</summary>
    private static bool IsDiscreteParameter(string name) =>
        IsSectionParameter(name) || string.Equals(name, "sixteenth_note", StringComparison.Ordinal);

    private static bool SectionChanged(TrackState state, Dictionary<string, float> parameters) =>
        parameters.TryGetValue(SectionParameter, out float value)
        && state.Parameters.TryGetValue(SectionParameter, out float previous)
        && Math.Abs(previous - value) > 1e-4f;

    private static void SetParameter(TrackState state, double output, string name, float value,
        List<AudioCommand> result) {
        state.Parameters[name] = value;
        if (state.Event.Length != 0)
            result.Add(Command(output, state.Id, state.Event, "setParameterValue", state,
                parameter: name, value: value));
    }

    private static void Stop(TrackState state, double output, List<AudioCommand> result) {
        result.Add(Command(output, state.Id, state.Event, "stop", state));
        state.Event = ""; state.Id = 0;
    }

    private static AudioCommand Command(double seconds, ulong id, string path, string operation,
        TrackState state, int? timeline = null, bool? paused = null, string? parameter = null,
        float? value = null) => new((ulong)Math.Max(0, seconds * 1_000_000_000d), id, path,
            operation, parameter, value, "music", new(new(state.Parameters, StringComparer.Ordinal), 1, 1,
                paused ?? state.Paused, timeline ?? 0, null));
}
