namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class AutoRecorder {
    private sealed record PendingRecordingStop(Level? Level, bool Save);

    private sealed record SealedPendingPlan(
        List<RecordingClip> Clips,
        string Output,
        bool Unedited,
        bool ReconstructBgm,
        bool RemoveFreezeFrames,
        RecordingExportOptions Options
    );

    private sealed record PendingDeathReplay(
        IReadOnlyList<RecordingClip> Clips,
        DateTime OccurredAt,
        string AreaSid,
        string Room,
        bool ReconstructBgm,
        bool RemoveFreezeFrames
    );

    private sealed record RecordingFinalizationJob(
        IReadOnlyList<RecordingClip> Clips,
        string Output,
        string Description,
        bool ReconstructBgm,
        bool RemoveFreezeFrames,
        bool PreferVideoCopy = false,
        long RecordedAtUnixMs = 0
    ) {
        public double Weight => Math.Max(0.1d, Clips.Sum(clip => clip.DurationSeconds));
    }

    private sealed class FinalizationProgressState(
        double weight,
        double progress,
        string description,
        long updateSequence
    ) {
        public double Weight { get; } = weight;
        public double Progress { get; set; } = progress;
        public string Description { get; set; } = description;
        public long UpdateSequence { get; set; } = updateSequence;
    }

    private sealed class FinalizationOutputProgressState(
        double progress,
        string description,
        long finalizationId,
        DateTime startedAt
    ) {
        public DateTime StartedAt { get; } = startedAt;
        public double Progress { get; set; } = progress;
        public string Description { get; set; } = description;
        public long FinalizationId { get; } = finalizationId;
    }
}
