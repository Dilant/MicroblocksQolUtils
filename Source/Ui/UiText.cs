namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Dialog lookup helpers shared by the Material UI pages and widgets.</summary>
internal static class UiText {
    /// <summary>
    /// Localized text for <paramref name="key"/>, or <paramref name="fallback"/> when the key is
    /// null/blank or has no dialog entry.
    /// </summary>
    public static string Get(string? key, string fallback) {
        if (string.IsNullOrWhiteSpace(key)) return fallback;
        string value = Dialog.Clean(key);
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"{{{key}}}"
            ? fallback
            : value;
    }

    /// <summary>
    /// Dialog lookup that preserves <c>{0}</c>-style placeholders;
    /// <see cref="Dialog.Clean"/> strips them.
    /// </summary>
    public static string Format(string? key, string fallback) {
        if (string.IsNullOrWhiteSpace(key)) return fallback;
        string value = Dialog.Has(key) ? Dialog.Get(key) : "";
        return string.IsNullOrWhiteSpace(value)
               || value == key
               || value == $"[{key}]"
            ? fallback
            : value;
    }
}
