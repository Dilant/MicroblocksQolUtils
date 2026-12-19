namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed record ManagedProfileEntry(
    string Owner,
    string Method,
    string? HookTarget,
    bool IsMod,
    double Milliseconds,
    double Percent
);
