using System.Text.RegularExpressions;
using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public sealed partial class MaterialChapterSelect {
    private static ChapterMetadata ResolveMetadata(AreaData area) {
        string key = area.Name ?? "";
        string author = CleanDialogValue(key + "_author", multiline: false);
        string description = FirstDialogValue(
            multiline: true,
            key + "_description",
            key + "_collabcredits"
        );
        List<ChapterMetadataTag> tags = ResolveMetadataTags(key + "_collabcreditstags");
        return new ChapterMetadata(author, description, tags);
    }

    private static string FirstDialogValue(bool multiline, params string[] keys) {
        foreach (string key in keys) {
            string value = CleanDialogValue(key, multiline);
            if (value.Length > 0) return value;
        }
        return "";
    }

    private static string CleanDialogValue(string key, bool multiline) {
        if (key.Length == 0 || !Dialog.Has(key)) return "";
        string cleaned = Dialog.Clean(key).Replace("\r", "");
        IEnumerable<string> lines = cleaned.Split('\n')
            .Select(line => WhitespaceRegex.Replace(line, " ").Trim())
            .Where(line => line.Length > 0);
        return multiline ? string.Join("\n", lines) : string.Join(" ", lines);
    }

    private static List<ChapterMetadataTag> ResolveMetadataTags(string key) {
        if (key.Length == 0 || !Dialog.Has(key)) return [];
        string raw = Dialog.Get(key).Replace("{break}", "\n").Replace("{n}", "\n");
        List<ChapterMetadataTag> tags = [];
        foreach (string rawLine in raw.Split('\n')) {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            Color? textColor = null;
            Color? borderColor = null;
            Color? fillColor = null;
            Match match = CollabTagRegex.Match(line);
            if (match.Success) {
                line = match.Groups["text"].Value.Trim();
                CaptureCollection keys = match.Groups["key"].Captures;
                CaptureCollection values = match.Groups["value"].Captures;
                for (int index = 0; index < Math.Min(keys.Count, values.Count); index++) {
                    Color? color = TryParseColor(values[index].Value);
                    switch (keys[index].Value) {
                        case "color": textColor = color; break;
                        case "borderColor": borderColor = color; break;
                        case "fillColor": fillColor = color; break;
                    }
                }
            } else {
                line = DialogCommandRegex.Replace(line, "").Trim();
            }
            if (line.Length > 0) tags.Add(new ChapterMetadataTag(line, textColor, borderColor, fillColor));
        }
        return tags;
    }

    private static Color? TryParseColor(string value) {
        try {
            return Calc.HexToColor(value);
        } catch {
            return null;
        }
    }

    private static Color ContrastColor(Color background) {
        float luminance = (background.R * 0.2126f + background.G * 0.7152f + background.B * 0.0722f) / 255f;
        return luminance > 0.58f ? new Color(28, 24, 31) : Color.White;
    }
}
