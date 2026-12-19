namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed partial class TextEntryOverlay {
    private string PageHint() => UiText("microblocks_qol_text_entry_hint",
        "Stick: select · A: type · B: cancel · Up: field");

    private static string UiText(string key, string fallback) {
        string value = Dialog.Clean(key);
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"{{{key}}}"
            ? fallback
            : value;
    }

    /// <summary>Dialog lookup that preserves <c>{0}</c>-style placeholders;
    /// <see cref="Dialog.Clean"/> strips them.</summary>
    private static string UiTextFormat(string key, string fallback) {
        string value = Dialog.Has(key) ? Dialog.Get(key) : "";
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"[{key}]"
            ? fallback
            : value;
    }

    /// <summary>The localized error reason, or null when valid.</summary>
    private string? ErrorMessage() => error switch {
        { Kind: TextEditErrorKind.TooShort } current => string.Format(
            UiTextFormat("microblocks_qol_modoptions_error_min_length", "至少需要 {0} 个字符"),
            current.MinLength),
        { Kind: TextEditErrorKind.SaveFailed } => UiText("microblocks_qol_modoptions_error_save", "保存失败"),
        _ => null
    };
}
