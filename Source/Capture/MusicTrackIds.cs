namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Stable per-instance ids for standalone music and snapshot tracks.</summary>
internal static class MusicTrackIds {
    private static readonly Dictionary<ulong, ulong> ids = [];
    private static ulong sequence;

    /// <summary>Keeps one id per live instance; a stop releases it so a reused pointer
    /// gets a new one.</summary>
    internal static ulong For(ulong instanceId, bool stop) {
        if (!ids.TryGetValue(instanceId, out ulong id)) ids[instanceId] = id = ++sequence;
        if (stop) ids.Remove(instanceId);
        return id;
    }

    internal static void Reset() => ids.Clear();
}
