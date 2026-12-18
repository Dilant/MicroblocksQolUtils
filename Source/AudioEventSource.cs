using System.Text.Json;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Validated command source, independent of FMOD and the rendering backend.</summary>
internal sealed record AudioEventSource(ulong OriginNanos, IReadOnlyList<AudioCommand> Commands) {
    /// <summary>Read a journal. A journal cut short by a crash (no footer, or a partial
    /// trailing line) still yields every complete command it holds: pending exports must
    /// be recoverable from a source that never got to stop cleanly.</summary>
    internal static AudioEventSource Read(string path) {
        ulong? origin = null;
        bool header = false, footer = false;
        long sequence = 0;
        List<AudioCommand> commands = [];
        using (JournalLineReader reader = new(path)) {
            while (reader.TryNext(out JsonDocument? document)) {
                using JsonDocument json = document!;
                var row = json.RootElement;
                string? type = row.TryGetProperty("type", out JsonElement kind) ? kind.GetString() : null;
                if (type == "header") {
                    if (header || row.GetProperty("version").GetInt32() != 2)
                        throw new InvalidDataException("Unsupported audio journal version.");
                    header = true;
                    continue;
                }
                if (!header) {
                    reader.MarkIncomplete();
                    break;
                }
                if (type == "origin") {
                    if (origin is not null) throw new InvalidDataException("Duplicate audio origin.");
                    origin = row.GetProperty("timestampNanos").GetUInt64();
                    continue;
                }
                if (type == "footer") {
                    footer = true;
                    if (!row.GetProperty("complete").GetBoolean() || row.GetProperty("events").GetInt64() != sequence)
                        reader.MarkIncomplete();
                    break;
                }
                if (type != "event") {
                    reader.MarkIncomplete();
                    break;
                }
                try {
                    if (row.GetProperty("sequence").GetInt64() != sequence + 1)
                        throw new InvalidDataException("Missing or unordered audio command.");
                    commands.Add(new(row.GetProperty("TimestampNanos").GetUInt64(),
                        row.GetProperty("InstanceId").GetUInt64(), row.GetProperty("EventPath").GetString()!,
                        row.GetProperty("Operation").GetString()!,
                        row.GetProperty("Parameter").ValueKind == JsonValueKind.Null ? null : row.GetProperty("Parameter").GetString(),
                        row.GetProperty("Value").ValueKind == JsonValueKind.Null ? null : row.GetProperty("Value").GetSingle(),
                        row.TryGetProperty("bus", out var bus) ? bus.GetString() : null,
                        row.TryGetProperty("State", out var state) && state.ValueKind != JsonValueKind.Null
                            ? state.Deserialize<AudioInstanceState>() : null,
                        row.TryGetProperty("Attributes", out var attributes) && attributes.ValueKind != JsonValueKind.Null
                            ? attributes.Deserialize<float[]>() : null));
                    sequence++;
                } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException
                    or KeyNotFoundException or FormatException or JsonException) {
                    // A crash can truncate the tail of the last command; keep the prefix.
                    reader.MarkIncomplete();
                    break;
                }
            }
            if (!header || !footer || reader.Incomplete || origin is null)
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/Recorder/EventReplay",
                    $"SFX journal {Path.GetFileName(path)} is incomplete (interrupted capture); replaying {commands.Count} command(s)");
        }
        return new(origin ?? 0, commands);
    }
}
