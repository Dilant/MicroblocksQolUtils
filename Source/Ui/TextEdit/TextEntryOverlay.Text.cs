namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class TextEntryOverlay {
    private string PageHint() => UiText.Get("microblocks_qol_text_entry_hint",
        "Stick: select · A: type · B: cancel · Up: field");

    /// <summary>The localized error reason, or null when valid.</summary>
    private string? ErrorMessage() => error switch {
        { Kind: TextEditErrorKind.TooShort } current => string.Format(
            UiText.Format("microblocks_qol_modoptions_error_min_length", "至少需要 {0} 个字符"),
            current.MinLength),
        { Kind: TextEditErrorKind.SaveFailed } => UiText.Get("microblocks_qol_modoptions_error_save", "保存失败"),
        _ => null
    };
}
