using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>
/// Decides whether a room's audio must stay locked to the captured video phase.
///
/// Name sniffing alone is not enough: a collab can build its own rhythm system whose
/// entities are named after the map, and then the exporter would treat a frame-perfect
/// room as an ordinary one, unpin its music and cut its frozen spans. So a room can
/// also declare itself explicitly (<c>mqol/rhythm</c>) and a level can opt in through
/// the <c>mqol_rhythm</c> session flag a trigger can set.
/// </summary>
internal static class RhythmMapDetector {
    /// <summary>Marker name a map can place in a room to declare it rhythm-sensitive.</summary>
    internal const string MarkerName = "mqol/rhythm";

    /// <summary>Session flag a level can set to treat every room as rhythm-sensitive.</summary>
    internal const string SessionFlag = "mqol_rhythm";

    private static readonly string[] RhythmMarkers = [
        // Declared by the map/mod itself.
        MarkerName,
        "mqolrhythm",
        // Vanilla and collab cassette systems (both drive music from the beat clock).
        "cassetteblock",
        "cassettelistener",
        "wonkycassetteblock",
        "cassettebadelineblock",
        // Common sync/tempo helpers.
        "rhythm",
        "musicsync",
        "syncedmusic",
        "beatblock",
        "tempo"
    ];

    // A cassette/rhythm room must not change the export policy of its neighbours.
    public static bool IsRhythmSensitive(Level? level, string roomName) =>
        level is not null && (IsFlagged(level.Session) || IsRhythmSensitive(level.Session.MapData, roomName));

    private static bool IsFlagged(Session? session) =>
        // A session built by tooling/tests has no flag list yet.
        session?.Flags is { } flags && flags.Contains(SessionFlag);

    public static bool IsRhythmSensitive(MapData? map, string roomName) =>
        IsRhythmSensitive(map?.Levels.FirstOrDefault(room => room.Name == roomName));

    public static bool IsRhythmSensitive(LevelData? room) => room is not null
        && (room.Entities.Any(entity => IsRhythmMarker(entity.Name))
            || room.Triggers.Any(trigger => IsRhythmMarker(trigger.Name)));

    private static bool IsRhythmMarker(string name) {
        string normalized = name.Replace("_", "", StringComparison.Ordinal)
            .Replace("-", "", StringComparison.Ordinal)
            .ToLowerInvariant();
        return RhythmMarkers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal));
    }
}
