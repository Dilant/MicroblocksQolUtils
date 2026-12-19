namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Why a text field's last submit failed.</summary>
internal enum TextEditErrorKind {
    TooShort,
    SaveFailed
}

/// <summary>A pending submit error; see <see cref="IsResolvedBy"/> for when it clears.</summary>
internal readonly record struct TextEditError(TextEditErrorKind Kind, int MinLength) {
    public static TextEditError TooShort(int minLength) => new(TextEditErrorKind.TooShort, minLength);
    public static TextEditError SaveFailed => new(TextEditErrorKind.SaveFailed, 0);

    /// <summary>True when <paramref name="length"/> resolves this error.</summary>
    public bool IsResolvedBy(int length) =>
        Kind == TextEditErrorKind.TooShort && length >= MinLength;
}
