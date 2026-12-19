namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private static string CleanGroupTitle(string collabName, string fallback) {
        string localized = Dialog.CleanLevelSet(collabName);
        if (!string.IsNullOrWhiteSpace(localized)
            && !string.Equals(localized, collabName, StringComparison.Ordinal)) return localized;
        string value = System.Text.RegularExpressions.Regex.Replace(collabName, "(?<=[a-z])(?=[A-Z])", " ");
        value = System.Text.RegularExpressions.Regex.Replace(value, "(?<=[0-9])(?=[A-Z][a-z])", " ");
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private static string CleanName(string dialogKey, string fallback) {
        string value = Dialog.Clean(dialogKey ?? "");
        return string.IsNullOrWhiteSpace(value) || value == dialogKey ? fallback : value;
    }

    private static List<string> WrapText(string value, float maxWidth, float scale, int maxLines) {
        List<string> lines = [];
        bool truncated = false;
        foreach (string paragraph in value.Replace("\r", "").Split('\n')) {
            string remaining = paragraph.Trim();
            if (remaining.Length == 0) continue;
            while (remaining.Length > 0) {
                if (lines.Count >= maxLines) {
                    truncated = true;
                    break;
                }
                int take = remaining.Length;
                while (take > 1 && SystemTtfFont.MeasureVisible(remaining[..take], scale).X > maxWidth) take--;
                if (take < remaining.Length) {
                    int whitespace = remaining.LastIndexOf(' ', take - 1, take);
                    if (whitespace > 0) take = whitespace;
                }
                lines.Add(remaining[..take].Trim());
                remaining = remaining[take..].TrimStart();
            }
            if (truncated) break;
        }
        if (truncated && lines.Count > 0)
            lines[^1] = MaterialTextUtil.Ellipsize(lines[^1] + "…", maxWidth, scale);
        return lines;
    }

    private static string UiText(string key, string fallback) {
        string value = Dialog.Clean(key);
        return string.IsNullOrWhiteSpace(value) || value == key ? fallback : value;
    }

    /// <summary>Dialog lookup that preserves <c>{0}</c> placeholders;
    /// <see cref="Dialog.Clean"/> strips them.</summary>
    private static string UiTextFormat(string key, string fallback) {
        string value = Dialog.Has(key) ? Dialog.Get(key) : "";
        return string.IsNullOrWhiteSpace(value) || value == key || value == $"[{key}]"
            ? fallback
            : value;
    }
}
