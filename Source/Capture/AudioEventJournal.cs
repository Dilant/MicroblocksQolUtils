using System.Text.Json;
using System.Threading.Channels;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed record AudioCommand(ulong TimestampNanos, ulong InstanceId, string EventPath,
    string Operation, string? Parameter = null, float? Value = null,
    string? Bus = null, AudioInstanceState? State = null, float[]? Attributes = null);

internal sealed record AudioInstanceState(Dictionary<string, float> Parameters, float Volume,
    float Pitch, bool Paused, int TimelineMilliseconds, float[]? Attributes);

internal static class AudioEventPaths {
    internal static bool IsMusic(string path) => path.Contains("/music/", StringComparison.OrdinalIgnoreCase);
    internal static bool IsSnapshot(string path) => path.StartsWith("snapshot:/", StringComparison.OrdinalIgnoreCase);
    internal static bool IsMusicOrSnapshot(string path) => IsMusic(path) || IsSnapshot(path);
}

/// <summary>Per-recording asynchronous journal. Publishing never writes files or waits for disk.</summary>
internal sealed class AudioEventJournal : IDisposable {
    private static readonly object Gate = new();
    private static readonly List<AudioEventJournal> Sinks = [];
    private readonly Channel<object> queue;
    private readonly Task writerTask;
    private long sequence;
    private long starts;
    private long dropped;
    private readonly Dictionary<string, int> startsByPath = new(StringComparer.Ordinal);
    private bool closed, incomplete;
    private Exception? failure;

    /// <summary>Journal diagnostics surfaced with the recording's stop/render log lines.</summary>
    internal long EventCount => Interlocked.Read(ref sequence);
    internal long StartCount => Interlocked.Read(ref starts);
    internal long DroppedCount => Interlocked.Read(ref dropped);

    /// <summary>Most frequent start events, so a missing event class is visible in the log.</summary>
    internal string StartBreakdown {
        get {
            lock (Gate) {
                int dashes = startsByPath.Where(pair => pair.Key.Contains("dash_", StringComparison.Ordinal))
                    .Sum(pair => pair.Value);
                string top = string.Join(", ", startsByPath.OrderByDescending(pair => pair.Value).Take(5)
                    .Select(pair => $"{pair.Key[(pair.Key.LastIndexOf('/') + 1)..]}={pair.Value}"));
                return $"dash={dashes}{(top.Length == 0 ? "" : ", " + top)}";
            }
        }
    }

    // A hard crash only loses the buffered tail: flush at least this often so the
    // journal stays usable for a crash-recovered export.
    private const int FlushIntervalMilliseconds = 250;

    internal AudioEventJournal(string path, int capacity = 16384) {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var writer = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
        queue = Channel.CreateBounded<object>(new BoundedChannelOptions(capacity) {
            SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait
        });
        writerTask = Task.Run(async () => {
            try {
                long lastFlush = Environment.TickCount64;
                await writer.WriteLineAsync("{\"type\":\"header\",\"version\":2,\"clock\":\"capture-monotonic-nanos\"}");
                await writer.FlushAsync();
                await foreach (object entry in queue.Reader.ReadAllAsync()) {
                    await writer.WriteLineAsync(JsonSerializer.Serialize(entry));
                    long now = Environment.TickCount64;
                    if (now - lastFlush < FlushIntervalMilliseconds) continue;
                    await writer.FlushAsync();
                    lastFlush = now;
                }
                await writer.WriteLineAsync(JsonSerializer.Serialize(new {
                    type = "footer", complete = !incomplete, events = sequence
                }));
            } catch (Exception e) { failure = e; }
            finally { await writer.DisposeAsync(); }
        });
        lock (Gate) Sinks.Add(this);
    }

    internal static void Publish(AudioCommand command) {
        lock (Gate) foreach (var sink in Sinks) sink.AcceptLocked(command);
    }
    internal void Accept(AudioCommand command) {
        lock (Gate) AcceptLocked(command);
    }
    private void AcceptLocked(AudioCommand command) {
        if (command.Operation == "start") {
            Interlocked.Increment(ref starts);
            startsByPath[command.EventPath] = startsByPath.GetValueOrDefault(command.EventPath) + 1;
        }
        Enqueue(new {
            type = "event", sequence = ++sequence, command.TimestampNanos,
            command.InstanceId, command.EventPath, command.Operation, command.Parameter, command.Value
            , bus = command.Bus ?? (AudioEventPaths.IsMusic(command.EventPath)
                ? "music" : "sfx"), command.State, command.Attributes
        });
    }
    internal void Start(ulong timestampNanos) {
        lock (Gate) Enqueue(new { type = "origin", timestampNanos });
    }
    private void Enqueue(object value) {
        // A full queue drops the command silently from the recording's point of view.
        // Count it so a silent SFX track can be told apart from a lost event stream.
        if (!closed && !queue.Writer.TryWrite(value)) { incomplete = true; Interlocked.Increment(ref dropped); }
    }
    internal void Finish(bool complete) {
        lock (Gate) {
            if (!closed) {
                incomplete |= !complete;
                closed = true;
                Sinks.Remove(this);
                queue.Writer.TryComplete();
            }
        }
        writerTask.GetAwaiter().GetResult();
        if (failure is not null) throw new IOException("Audio event journal writer failed.", failure);
        if (incomplete) throw new InvalidDataException("Audio event journal is incomplete.");
    }
    public void Dispose() {
        lock (Gate) {
            if (!closed) {
                incomplete = true;
                closed = true;
                Sinks.Remove(this);
                queue.Writer.TryComplete();
            }
        }
        writerTask.GetAwaiter().GetResult();
    }
}
