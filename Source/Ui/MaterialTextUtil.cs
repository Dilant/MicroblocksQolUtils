namespace Celeste.Mod.MicroblocksQolUtils;

internal static class MaterialTextUtil {
    private const string Ellipsis = "…";

    public static string Ellipsize(
        string value,
        float maxWidth,
        float scale,
        UiFontWeight weight = UiFontWeight.Regular,
        bool byAdvance = false
    ) {
        if (string.IsNullOrEmpty(value) || maxWidth <= 0f) return maxWidth > 0f ? value : "";
        // byAdvance counts spaces; the ink width is used otherwise.
        float Width(string text) => byAdvance
            ? MaterialText.MeasureAdvance(text, scale, weight)
            : MaterialText.MeasureVisible(text, scale, weight).X;
        if (Width(value) <= maxWidth) return value;
        if (Width(Ellipsis) > maxWidth) return "";

        List<string> atoms = MaterialText.SplitAtoms(value);
        int low = 0;
        int high = atoms.Count;
        while (low < high) {
            int middle = (low + high + 1) / 2;
            string candidate = Concat(atoms, middle).TrimEnd() + Ellipsis;
            if (Width(candidate) <= maxWidth) low = middle;
            else high = middle - 1;
        }
        return Concat(atoms, low).TrimEnd() + Ellipsis;
    }

    public static List<string> WrapLines(
        string value,
        float maxWidth,
        float scale,
        int maxLines,
        UiFontWeight weight = UiFontWeight.Regular
    ) => WrapLines(value, maxWidth, scale, maxLines, out _, weight);

    public static List<string> WrapLines(
        string value,
        float maxWidth,
        float scale,
        int maxLines,
        out bool truncated,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        List<string> lines = [];
        truncated = false;
        if (string.IsNullOrWhiteSpace(value) || maxWidth <= 0f || maxLines <= 0) return lines;
        bool wasTruncated = false;
        foreach (string paragraph in value.Replace("\r", "").Split('\n')) {
            string remaining = paragraph.Trim();
            if (remaining.Length == 0) continue;
            while (remaining.Length > 0) {
                if (lines.Count >= maxLines) {
                    wasTruncated = true;
                    break;
                }
                if (MaterialText.MeasureVisible(remaining, scale, weight).X <= maxWidth) {
                    lines.Add(remaining);
                    remaining = "";
                    continue;
                }
                List<string> atoms = MaterialText.SplitAtoms(remaining);
                int low = 1;
                int high = atoms.Count;
                while (low < high) {
                    int middle = (low + high + 1) / 2;
                    if (MaterialText.MeasureVisible(Concat(atoms, middle), scale, weight).X <= maxWidth)
                        low = middle;
                    else high = middle - 1;
                }
                string prefix = Concat(atoms, low);
                int take = prefix.Length;
                int whitespace = prefix.LastIndexOf(' ');
                if (whitespace > 0) take = whitespace;
                lines.Add(prefix[..take].TrimEnd());
                remaining = remaining[take..].TrimStart();
            }
            if (wasTruncated) break;
        }
        if (wasTruncated && lines.Count > 0) {
            lines[^1] = Ellipsize(lines[^1] + Ellipsis, maxWidth, scale, weight);
        }
        truncated = wasTruncated;
        return lines;
    }

    private static string Concat(List<string> atoms, int count) {
        if (count <= 0) return "";
        if (count >= atoms.Count) return string.Concat(atoms);
        int length = 0;
        for (int index = 0; index < count; index++) length += atoms[index].Length;
        return string.Create(length, (atoms, count), static (span, state) => {
            int offset = 0;
            for (int index = 0; index < state.Item2; index++) {
                string atom = state.Item1[index];
                atom.AsSpan().CopyTo(span[offset..]);
                offset += atom.Length;
            }
        });
    }
}
