namespace Celeste.Mod.MicroblocksQolUtils;

internal static partial class AudioEventReplayRenderer {
    private static Dictionary<string, Guid> LoadBanks(FMOD.Studio.System studio, IReadOnlyList<AudioCommand> commands) {
        string root = FindCelesteRoot();
        string bankRoot = Path.Combine(root, "Content", "FMOD", "Desktop");
        string[] names = ["Master Bank.bank", "Master Bank.strings.bank", "sfx.bank", "ui.bank", "dlc_sfx.bank",
            "music.bank", "dlc_music.bank"];
        foreach (string name in names) {
            string path = Path.Combine(bankRoot, name);
            if (!File.Exists(path)) continue;
            Check(studio.loadBankFile(path, FMOD.Studio.LOAD_BANK_FLAGS.NORMAL, out var bank), $"load bank {name}");
            if (bank.isValid()) Check(bank.loadSampleData(), $"load samples {name}");
        }
        // Mod banks frequently have no strings bank: Everest resolves their .guids
        // aliases itself. Recreate both the bank and that lookup in the offline
        // system instead of treating an unknown path as a successfully silent event.
        HashSet<string> wanted = commands.Where(c => c.Operation == "start")
            .Select(c => c.EventPath).ToHashSet(StringComparer.Ordinal);
        Dictionary<string, Guid> eventIds = new(StringComparer.Ordinal);
        foreach (var (asset, liveBank) in Audio.Banks.ModCache.ToArray()) {
            if (!liveBank.isValid()) continue;
            Check(liveBank.getEventList(out var events), $"enumerate bank {asset.PathVirtual}");
            bool needed = false;
            foreach (var description in events) {
                string path = Audio.GetEventName(description) ?? "";
                Check(description.getID(out Guid id), $"identify event {path}");
                if (!wanted.Contains(path) && !wanted.Contains("guid://" + id)) continue;
                eventIds[path] = id;
                needed = true;
            }
            if (!needed) continue;
            // Stream works for both unpacked and ZIP-backed Everest assets. FMOD's
            // loadBankMemory copies the bytes, so no live bank/stream is reused.
            using Stream input = asset.Stream;
            using MemoryStream bytes = new();
            input.CopyTo(bytes);
            Check(studio.loadBankMemory(bytes.ToArray(), FMOD.Studio.LOAD_BANK_FLAGS.NORMAL, out var bank),
                $"load mod bank {asset.PathVirtual}");
            Check(bank.loadSampleData(), $"load mod samples {asset.PathVirtual}");
        }
        Check(studio.flushSampleLoading(), "flush FMOD samples");
        return eventIds;
    }

    private static string FindCelesteRoot() {
        string root = Environment.GetEnvironmentVariable("CELESTE_ROOT")
            ?? Path.GetDirectoryName(typeof(Audio).Assembly.Location)!;
        if (!File.Exists(Path.Combine(root, "Celeste.dll")))
            throw new DirectoryNotFoundException($"Celeste installation not found: {root}");
        return root;
    }
}
