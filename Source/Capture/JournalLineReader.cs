using System.Text.Json;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>JSON-lines journal reader that keeps the complete prefix when a crash truncates the tail.</summary>
internal sealed class JournalLineReader : IDisposable {
    private readonly IEnumerator<string> lines;

    internal JournalLineReader(string path) => lines = File.ReadLines(path).GetEnumerator();

    internal bool Incomplete { get; private set; }

    internal bool TryNext(out JsonDocument? document) {
        document = null;
        while (lines.MoveNext()) {
            string line = lines.Current;
            if (string.IsNullOrWhiteSpace(line)) continue;
            try {
                document = JsonDocument.Parse(line);
                return true;
            } catch (JsonException) {
                Incomplete = true;
                return false;
            }
        }
        return false;
    }

    internal void MarkIncomplete() => Incomplete = true;

    public void Dispose() => lines.Dispose();
}
