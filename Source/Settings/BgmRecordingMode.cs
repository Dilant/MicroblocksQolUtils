namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>
/// How the exported BGM relates to the video edit. Member names are serialized in
/// existing settings files, so they keep their historical spelling:
/// <c>CaptureGameMix</c> = what the player heard (every room follows the source phase),
/// <c>SfxOnlyWithPostMix</c> = reconstruct from FMOD events and splice seamlessly,
/// with rhythm rooms still following the source phase.
/// </summary>
public enum BgmRecordingMode {
    CaptureGameMix,
    SfxOnlyWithPostMix
}
