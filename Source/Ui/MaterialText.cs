using System.Globalization;
using System.Reflection;
using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal static class MaterialText {
    private const int MaxCachedTexts = 512;
    private const int MaxCacheableLength = 2048;
    private readonly record struct EmojiGlyph(MTexture Texture, bool Monochrome);

    private readonly record struct Segment(string Raw, EmojiGlyph? Emoji) {
        public bool IsEmoji => Emoji.HasValue;
    }

    private readonly record struct Geometry(Vector2 VisualLocation, Vector2 VisualSize, float TotalAdvance);

    private sealed class ParsedText(List<Segment> segments, bool hasEmoji) {
        public List<Segment> Segments { get; } = segments;
        public bool HasEmoji { get; } = hasEmoji;
    }

    private static readonly Dictionary<string, ParsedText> parsedTexts = [];
    private static bool emojiReflectionInitialized;
    private static bool emojiReflectionFailed;
    private static MethodInfo? emojiTryGet;
    private static MethodInfo? emojiIsMonochrome;
    private static MethodInfo? emojiAuto;
    private static FieldInfo? emojiCharsField;

    public static void ClearCache() => parsedTexts.Clear();

    public static void DrawVisual(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        float alpha,
        UiFontWeight weight = UiFontWeight.Regular
    ) => DrawVisualCore(text, position, justify, scale, color * alpha, weight);

    internal static void DrawVisualCore(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return;
        if (!text.Contains(':')) {
            SystemTtfFont.DrawVisualRaw(text, position, justify, scale, color, weight: weight);
            return;
        }
        ParsedText parsed = ParseCached(text);
        if (!parsed.HasEmoji) {
            SystemTtfFont.DrawVisualRaw(text, position, justify, scale, color, weight: weight);
            return;
        }
        float lineHeight = SystemTtfFont.LineHeight(scale);
        Geometry geometry = MeasureGeometry(parsed, scale, weight, lineHeight);
        Vector2 drawOrigin = position - (geometry.VisualLocation + geometry.VisualSize * justify);
        DrawSegments(parsed, drawOrigin, scale, weight, lineHeight, color);
    }

    internal static void DrawAdvanceCore(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return;
        if (!text.Contains(':')) {
            SystemTtfFont.DrawAdvanceRaw(text, position, justify, scale, color, weight);
            return;
        }
        ParsedText parsed = ParseCached(text);
        if (!parsed.HasEmoji) {
            SystemTtfFont.DrawAdvanceRaw(text, position, justify, scale, color, weight);
            return;
        }
        float lineHeight = SystemTtfFont.LineHeight(scale);
        Geometry geometry = MeasureGeometry(parsed, scale, weight, lineHeight);
        Vector2 drawOrigin = new(
            position.X - geometry.TotalAdvance * justify.X,
            position.Y - (geometry.VisualLocation.Y + geometry.VisualSize.Y * justify.Y));
        DrawSegments(parsed, drawOrigin, scale, weight, lineHeight, color);
    }

    private static void DrawSegments(ParsedText parsed, Vector2 drawOrigin, float scale,
        UiFontWeight weight, float lineHeight, Color textColor) {
        float opacity = textColor.A / 255f;
        float emojiHeight = lineHeight * 0.9f;
        float penX = 0f;
        foreach (Segment segment in parsed.Segments) {
            if (segment.Emoji is { } glyph) {
                float width = EmojiWidth(glyph, emojiHeight);
                Color tint = glyph.Monochrome ? textColor : Color.White * opacity;
                glyph.Texture.DrawCentered(
                    new Vector2(drawOrigin.X + penX + width * 0.5f, drawOrigin.Y + lineHeight * 0.5f),
                    tint, emojiHeight / Math.Max(1, glyph.Texture.Height));
                penX += width;
            } else {
                SystemTtfFont.DrawAdvanceLayout(segment.Raw, drawOrigin + new Vector2(penX, 0f),
                    Vector2.Zero, scale, textColor, weight);
                penX += SystemTtfFont.MeasureAdvanceRaw(segment.Raw, scale, weight);
            }
        }
    }

    public static float MeasureAdvance(
        string text,
        float scale,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return 0f;
        if (!text.Contains(':')) return SystemTtfFont.MeasureAdvanceRaw(text, scale, weight);
        ParsedText parsed = ParseCached(text);
        if (!parsed.HasEmoji) return SystemTtfFont.MeasureAdvanceRaw(text, scale, weight);
        return MeasureGeometry(parsed, scale, weight, SystemTtfFont.LineHeight(scale)).TotalAdvance;
    }

    public static Vector2 MeasureVisible(
        string text,
        float scale,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return Vector2.Zero;
        if (!text.Contains(':')) return SystemTtfFont.MeasureVisibleRaw(text, scale, weight);
        ParsedText parsed = ParseCached(text);
        if (!parsed.HasEmoji) return SystemTtfFont.MeasureVisibleRaw(text, scale, weight);
        return MeasureGeometry(parsed, scale, weight, SystemTtfFont.LineHeight(scale)).VisualSize;
    }

    public static List<string> SplitAtoms(string text) {
        List<string> atoms = [];
        if (string.IsNullOrEmpty(text)) return atoms;
        if (!text.Contains(':')) {
            AddGraphemeAtoms(text, atoms);
            return atoms;
        }
        foreach (Segment segment in ParseCached(text).Segments) {
            if (segment.IsEmoji) {
                atoms.Add(segment.Raw);
                continue;
            }
            AddGraphemeAtoms(segment.Raw, atoms);
        }
        return atoms;
    }

    private static void AddGraphemeAtoms(string text, List<string> atoms) {
        int[] starts = StringInfo.ParseCombiningCharacters(text);
        for (int index = 0; index < starts.Length; index++) {
            int start = starts[index];
            int end = index + 1 < starts.Length ? starts[index + 1] : text.Length;
            atoms.Add(text[start..end]);
        }
    }

    private static Geometry MeasureGeometry(ParsedText parsed, float scale, UiFontWeight weight,
        float lineHeight) {
        float emojiHeight = lineHeight * 0.9f;
        float penX = 0f;
        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;
        bool hasInk = false;
        foreach (Segment segment in parsed.Segments) {
            if (segment.Emoji is { } glyph) {
                float width = EmojiWidth(glyph, emojiHeight);
                float top = (lineHeight - emojiHeight) * 0.5f;
                Accumulate(ref minX, ref minY, ref maxX, ref maxY, penX, top,
                    penX + width, top + emojiHeight);
                hasInk = true;
                penX += width;
            } else {
                SystemTtfFont.RunMetrics metrics = SystemTtfFont.MeasureRunRaw(segment.Raw, scale, weight);
                if (metrics.VisualSize.X > 0f && metrics.VisualSize.Y > 0f) {
                    float left = penX + metrics.VisualLocation.X;
                    float top = metrics.VisualLocation.Y;
                    Accumulate(ref minX, ref minY, ref maxX, ref maxY, left, top,
                        left + metrics.VisualSize.X, top + metrics.VisualSize.Y);
                    hasInk = true;
                }
                penX += metrics.LayoutSize.X;
            }
        }
        if (!hasInk) return new Geometry(Vector2.Zero, new Vector2(penX, lineHeight), penX);
        return new Geometry(new Vector2(minX, minY), new Vector2(maxX - minX, maxY - minY), penX);
    }

    private static void Accumulate(ref float minX, ref float minY, ref float maxX, ref float maxY,
        float left, float top, float right, float bottom) {
        if (left < minX) minX = left;
        if (top < minY) minY = top;
        if (right > maxX) maxX = right;
        if (bottom > maxY) maxY = bottom;
    }

    private static float EmojiWidth(EmojiGlyph glyph, float height) =>
        height * glyph.Texture.Width / Math.Max(1, glyph.Texture.Height);

    private static ParsedText ParseCached(string text) {
        if (parsedTexts.TryGetValue(text, out ParsedText? cached)) return cached;
        List<Segment> segments = Parse(text);
        ParsedText parsed = new(segments, HasEmoji(segments));
        if (text.Length <= MaxCacheableLength) {
            if (parsedTexts.Count >= MaxCachedTexts) parsedTexts.Clear();
            parsedTexts[text] = parsed;
        }
        return parsed;
    }

    private static bool HasEmoji(List<Segment> segments) {
        foreach (Segment segment in segments) {
            if (segment.IsEmoji) return true;
        }
        return false;
    }

    private static List<Segment> Parse(string text) {
        List<Segment> segments = [];
        if (string.IsNullOrEmpty(text)) return segments;
        if (!text.Contains(':')) {
            segments.Add(new Segment(text, null));
            return segments;
        }
        int segmentStart = 0;
        int index = 0;
        while (index < text.Length) {
            if (text[index] == ':') {
                int close = text.IndexOf(':', index + 1);
                if (close > index + 1) {
                    string name = text[(index + 1)..close];
                    if (TryResolveEmoji(name, out EmojiGlyph glyph)) {
                        if (index > segmentStart)
                            segments.Add(new Segment(text[segmentStart..index], null));
                        segments.Add(new Segment(text[index..(close + 1)], glyph));
                        index = close + 1;
                        segmentStart = index;
                        continue;
                    }
                }
            }
            index++;
        }
        if (segmentStart < text.Length)
            segments.Add(new Segment(text[segmentStart..], null));
        return segments;
    }

    private static bool TryResolveEmoji(string name, out EmojiGlyph glyph) {
        glyph = default;
        if (name.Length == 0) return false;
        if (GFX.Gui is not null) {
            string key = "emoji/" + name;
            if (GFX.Gui.Has(key)) {
                glyph = new EmojiGlyph(GFX.Gui[key], false);
                return true;
            }
            string monochromeKey = key + ".m";
            if (GFX.Gui.Has(monochromeKey)) {
                glyph = new EmojiGlyph(GFX.Gui[monochromeKey], true);
                return true;
            }
        }
        return TryResolveRegisteredEmoji(name, out glyph);
    }

    private static bool TryResolveRegisteredEmoji(string name, out EmojiGlyph glyph) {
        glyph = default;
        if (emojiReflectionFailed) return false;
        InitializeEmojiReflection();
        if (emojiReflectionFailed || emojiTryGet is null || emojiIsMonochrome is null) return false;
        try {
            if (GFX.Gui is not null) emojiAuto?.Invoke(null, null);
            object?[] arguments = [name, '\0'];
            if (emojiTryGet.Invoke(null, arguments) is not true || arguments[1] is not char code)
                return false;
            if (emojiCharsField?.GetValue(null) is not List<Monocle.PixelFontCharacter> chars)
                return false;
            for (int index = chars.Count - 1; index >= 0; index--) {
                Monocle.PixelFontCharacter character = chars[index];
                if (character.Character != code || character.Texture is null) continue;
                bool monochrome = emojiIsMonochrome.Invoke(null, [code]) is true;
                glyph = new EmojiGlyph(character.Texture, monochrome);
                return true;
            }
            return false;
        } catch (Exception exception) {
            emojiReflectionFailed = true;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialText");
            return false;
        }
    }

    private static void InitializeEmojiReflection() {
        if (emojiReflectionInitialized) return;
        emojiReflectionInitialized = true;
        try {
            Type? emojiType = null;
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies()) {
                emojiType = assembly.GetType("Celeste.Mod.Emoji", throwOnError: false);
                if (emojiType is not null) break;
            }
            if (emojiType is null) {
                emojiReflectionFailed = true;
                return;
            }
            emojiTryGet = emojiType.GetMethod("TryGet", BindingFlags.Static | BindingFlags.Public);
            emojiIsMonochrome = emojiType.GetMethod("IsMonochrome",
                BindingFlags.Static | BindingFlags.Public);
            emojiAuto = emojiType.GetMethod("Auto",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            emojiCharsField = emojiType.GetField("_Chars",
                BindingFlags.Static | BindingFlags.NonPublic);
        } catch (Exception exception) {
            emojiReflectionFailed = true;
            Logger.LogDetailed(exception, "MicroblocksQolUtils/MaterialText");
        }
    }
}
