using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>Caret and selection geometry from glyph pen advances.</summary>
internal static class TextEditGeometry {
    /// <summary>
    /// The visible slice around the caret, its start index, and the caret offset inside it.
    /// </summary>
    public static TextWindow Window(TextEditBuffer buffer, float maxWidth, float scale,
        UiFontWeight weight) {
        string text = buffer.Text;
        // Smallest start whose slice to the caret fits.
        int start = 0;
        if (buffer.Cursor > 0) {
            float limit = maxWidth - 10f;
            int low = 0;
            int high = buffer.Cursor;
            while (low < high) {
                int middle = (low + high) / 2;
                if (PrefixWidth(text, middle, buffer.Cursor, scale, weight) <= limit) high = middle;
                else low = middle + 1;
            }
            start = low;
        }
        string shown = start >= text.Length ? "" : text[start..];
        if (PrefixWidth(text, start, text.Length, scale, weight) > maxWidth) {
            shown = MaterialTextUtil.Ellipsize(shown, maxWidth, scale, weight, byAdvance: true);
        }
        return new TextWindow(shown, start, Math.Clamp(buffer.Cursor - start, 0, shown.Length));
    }

    /// <summary>Maps a local x offset inside a <see cref="TextWindow"/> to a caret index.</summary>
    public static int IndexFromX(TextEditBuffer buffer, float localX, TextWindow window, float scale,
        UiFontWeight weight) {
        string text = buffer.Text;
        int end = Math.Min(window.Start + window.Text.Length, text.Length);
        // Largest index whose prefix width is still at or below localX.
        int belowIndex = window.Start;
        int low = window.Start;
        int high = end;
        while (low <= high) {
            int middle = (low + high) / 2;
            if (PrefixWidth(text, window.Start, middle, scale, weight) <= localX) {
                belowIndex = middle;
                low = middle + 1;
            } else {
                high = middle - 1;
            }
        }
        float below = PrefixWidth(text, window.Start, belowIndex, scale, weight);
        int chosen = belowIndex;
        if (belowIndex < end) {
            float above = PrefixWidth(text, window.Start, belowIndex + 1, scale, weight);
            if (localX - below > above - localX) chosen = belowIndex + 1;
        }
        return FirstIndexAtWidth(text, window.Start, end,
            PrefixWidth(text, window.Start, chosen, scale, weight), scale, weight);
    }

    /// <summary>Smallest index in [from, to] reaching <paramref name="value"/> width.</summary>
    private static int FirstIndexAtWidth(string text, int from, int to, float value, float scale,
        UiFontWeight weight) {
        int low = from;
        int high = to;
        while (low < high) {
            int middle = (low + high) / 2;
            if (PrefixWidth(text, from, middle, scale, weight) >= value) high = middle;
            else low = middle + 1;
        }
        return low;
    }

    private static float PrefixWidth(string text, int from, int to, float scale, UiFontWeight weight) =>
        SystemTtfFont.MeasureAdvance(text[from..to], scale, weight);

    public readonly record struct TextWindow(string Text, int Start, int CaretOffset);
}
