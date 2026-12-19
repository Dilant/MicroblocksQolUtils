namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Blink phase of one caret.</summary>
internal sealed class TextCaretBlink {
    /// <summary>Half the blink cycle; the caret shows during the first half.</summary>
    public const float HalfPeriod = 0.53f;

    private const float Period = HalfPeriod * 2f;

    private float elapsed;

    /// <summary>True while the caret is in the visible half of the cycle.</summary>
    public bool Visible => elapsed < HalfPeriod;

    /// <summary>Restarts the cycle so the caret is visible from this frame on.</summary>
    public void Reset() => elapsed = 0f;

    public void Advance(float deltaTime) {
        if (deltaTime <= 0f) return;
        elapsed = (elapsed + deltaTime) % Period;
    }
}
