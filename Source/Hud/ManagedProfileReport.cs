namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed record ManagedProfileReport(
    DateTime CapturedAt,
    double DurationSeconds,
    int StackSamples,
    double UpdateCpuMilliseconds,
    double RenderCpuMilliseconds,
    double OtherCpuMilliseconds,
    int FrameCount,
    double AverageFrameMilliseconds,
    double MaximumFrameMilliseconds,
    double MaximumUpdateMilliseconds,
    double MaximumRenderMilliseconds,
    IReadOnlyList<ManagedProfileEntry> Update,
    IReadOnlyList<ManagedProfileEntry> Render,
    string TracePath,
    string SummaryPath
);
