using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Celeste.Mod.MicroblocksQolUtils;

public enum UiFontWeight {
    Regular,
    Bold
}

/// <summary>
/// Renders complete text runs through the portable Rust shaping and hinting
/// pipeline, then draws every texel at one physical screen pixel.
/// </summary>
public static class SystemTtfFont {
    private const float BasePixelSize = 42f;
    private const float BaseLineHeight = 54f;
    private const int MaxCachedRuns = 512;
    private static readonly Dictionary<TextRunKey, TextRunCacheEntry> Runs = [];
    private static readonly LinkedList<TextRunKey> RunLru = [];
    private static string loadedIdentity = "";
    internal static int FontRevision { get; private set; }
    internal static int FontScalePercent => MicroblocksQolUtilsModule.Settings.FontScalePercent;
    internal static int UiScaleThousand => (int)MathF.Round(HiDpiSupport.UiScale * 1000f);

    public static void Prepare() {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        if (string.IsNullOrWhiteSpace(settings.FontFile)) {
            string resolvedFamily = UiFontCatalog.ResolveFamily(settings.FontFamily);
            if (!string.Equals(settings.FontFamily, resolvedFamily, StringComparison.Ordinal)) {
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils",
                    $"Configured UI font '{settings.FontFamily}' is unavailable; using '{resolvedFamily}'.");
                settings.FontFamily = resolvedFamily;
            }
        }
        string identity = string.IsNullOrWhiteSpace(settings.FontFile)
            ? $"family:{settings.FontFamily.Trim()}"
            : $"file:{Path.GetFullPath(Environment.ExpandEnvironmentVariables(settings.FontFile.Trim()))}";
        if (loadedIdentity.Length > 0
            && string.Equals(identity, loadedIdentity, StringComparison.OrdinalIgnoreCase))
            return;

        Dispose();
        if (identity.StartsWith("file:", StringComparison.Ordinal)) {
            string path = identity[5..];
            if (!File.Exists(path)) throw new FileNotFoundException("Configured UI font does not exist.", path);
        }

        loadedIdentity = identity;
        Logger.Log(LogLevel.Info, "MicroblocksQolUtils",
            $"Using portable swash UI rasterizer ({identity})");
    }

    public static Vector2 Measure(string text, float scale = 1f, UiFontWeight weight = UiFontWeight.Regular) =>
        MeasureMetrics(text, RasterContext.Create(scale), weight).LayoutSize;

    public static Vector2 MeasureVisible(
        string text,
        float scale = 1f,
        UiFontWeight weight = UiFontWeight.Regular
    ) => MaterialText.MeasureVisible(text, scale, weight);

    internal static Vector2 MeasureVisibleRaw(
        string text,
        float scale,
        UiFontWeight weight
    ) => MeasureMetrics(text, RasterContext.Create(scale), weight).VisualBounds.Size;

    /// <summary>Sum of glyph advances; includes spaces and other inkless characters.</summary>
    public static float MeasureAdvance(
        string text,
        float scale = 1f,
        UiFontWeight weight = UiFontWeight.Regular
    ) => MaterialText.MeasureAdvance(text, scale, weight);

    internal static float MeasureAdvanceRaw(
        string text,
        float scale,
        UiFontWeight weight
    ) => MeasureMetrics(text, RasterContext.Create(scale), weight).LayoutSize.X;

    internal readonly record struct RunMetrics(
        Vector2 LayoutSize,
        Vector2 VisualLocation,
        Vector2 VisualSize
    );

    internal static RunMetrics MeasureRunRaw(string text, float scale, UiFontWeight weight) {
        if (string.IsNullOrEmpty(text)) return new RunMetrics(Vector2.Zero, Vector2.Zero, Vector2.Zero);
        RasterContext context = RasterContext.Create(scale);
        TextRun run = GetRun(text, context, weight, Color.White);
        FloatRect visual = context.ToLayout(run.VisualBoundsPixels);
        return new RunMetrics(context.ToLayout(run.LayoutPixels), visual.Location, visual.Size);
    }

    public static float LineHeight(float scale = 1f) {
        RasterContext context = RasterContext.Create(scale);
        return context.LineHeightPixels * context.TextureScale.Y;
    }

    public static void Draw(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        float outline = 0f,
        Color? outlineColor = null,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return;
        Prepare();
        RasterContext context = RasterContext.Create(scale);
        Vector2 origin = MeasureMetrics(text, context, weight).LayoutSize * justify;
        DrawWithOutline(text, position, origin, context, color, outline, outlineColor, weight);
    }

    public static void DrawVisual(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        float outline = 0f,
        Color? outlineColor = null,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (outline > 0f) {
            DrawVisualRaw(text, position, justify, scale, color, outline, outlineColor, weight);
            return;
        }
        MaterialText.DrawVisualCore(text, position, justify, scale, color, weight);
    }

    internal static void DrawVisualRaw(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        float outline = 0f,
        Color? outlineColor = null,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return;
        Prepare();
        RasterContext context = RasterContext.Create(scale);
        TextMetrics metrics = MeasureMetrics(text, context, weight);
        Vector2 origin = metrics.VisualBounds.Location + metrics.VisualBounds.Size * justify;
        DrawWithOutline(text, position, origin, context, color, outline, outlineColor, weight);
    }

    /// <summary>
    /// Draws a run with its pen origin at <paramref name="position"/>,
    /// so leading spaces keep their real width. Vertical justification stays ink based.
    /// </summary>
    public static void DrawAdvance(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        UiFontWeight weight = UiFontWeight.Regular
    ) => MaterialText.DrawAdvanceCore(text, position, justify, scale, color, weight);

    internal static void DrawAdvanceRaw(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return;
        Prepare();
        RasterContext context = RasterContext.Create(scale);
        TextMetrics metrics = MeasureMetrics(text, context, weight);
        Vector2 origin = new(
            metrics.LayoutSize.X * justify.X,
            metrics.VisualBounds.Location.Y + metrics.VisualBounds.Size.Y * justify.Y);
        DrawCore(text, position, origin, context, color, weight);
    }

    /// <summary>
    /// Draws a run with its pen origin at <paramref name="position"/> and layout-based
    /// vertical justification, so consecutive runs share a baseline.
    /// </summary>
    public static void DrawAdvanceLayout(
        string text,
        Vector2 position,
        Vector2 justify,
        float scale,
        Color color,
        UiFontWeight weight = UiFontWeight.Regular
    ) {
        if (string.IsNullOrEmpty(text)) return;
        Prepare();
        RasterContext context = RasterContext.Create(scale);
        TextMetrics metrics = MeasureMetrics(text, context, weight);
        Vector2 origin = metrics.LayoutSize * justify;
        DrawCore(text, position, origin, context, color, weight);
    }

    public static void Dispose() {
        foreach (TextRunCacheEntry entry in Runs.Values) entry.Run.Texture?.Dispose();
        Runs.Clear();
        RunLru.Clear();
        loadedIdentity = "";
        FontRevision++;
    }

    private static void DrawWithOutline(
        string text,
        Vector2 position,
        Vector2 origin,
        RasterContext context,
        Color color,
        float outline,
        Color? outlineColor,
        UiFontWeight weight
    ) {
        if (outline > 0f) {
            Color stroke = outlineColor ?? Color.Black;
            DrawCore(text, position + new Vector2(-outline, 0f), origin, context, stroke, weight);
            DrawCore(text, position + new Vector2(outline, 0f), origin, context, stroke, weight);
            DrawCore(text, position + new Vector2(0f, -outline), origin, context, stroke, weight);
            DrawCore(text, position + new Vector2(0f, outline), origin, context, stroke, weight);
        }
        DrawCore(text, position, origin, context, color, weight);
    }

    private static void DrawCore(
        string text,
        Vector2 position,
        Vector2 origin,
        RasterContext context,
        Color color,
        UiFontWeight weight
    ) {
        TextRun run = GetRun(text, context, weight, color);
        if (run.Texture is null) return;
        Color tint = OpacityTint(color);
        Vector2 at = position + context.ToLayout(run.TextureOffsetPixels) - origin;
        at = context.SnapToPixel(at);
        Monocle.Draw.SpriteBatch.Draw(
            run.Texture,
            at,
            null,
            tint,
            0f,
            Vector2.Zero,
            context.TextureScale,
            SpriteEffects.None,
            0f
        );
    }

    private static TextMetrics MeasureMetrics(string text, RasterContext context, UiFontWeight weight) {
        if (string.IsNullOrEmpty(text)) return new TextMetrics(Vector2.Zero, FloatRect.Empty);
        TextRun run = GetRun(text, context, weight, Color.White);
        return new TextMetrics(
            context.ToLayout(run.LayoutPixels),
            context.ToLayout(run.VisualBoundsPixels)
        );
    }

    private static TextRun GetRun(string text, RasterContext context, UiFontWeight weight, Color color) {
        Prepare();
        RasterShared.BaseColor baseColor = RasterShared.GetBaseColor(color);
        TextRunKey key = new(text, context.PixelSize, context.LineHeightPixels, weight,
            baseColor.Red, baseColor.Green, baseColor.Blue);
        if (Runs.TryGetValue(key, out TextRunCacheEntry? cached)) {
            RunLru.Remove(cached.Node);
            RunLru.AddFirst(cached.Node);
            return cached.Run;
        }

        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        string fontFamily = string.IsNullOrWhiteSpace(settings.FontFamily)
            ? "Microsoft YaHei UI"
            : settings.FontFamily.Trim();
        string fontFile = string.IsNullOrWhiteSpace(settings.FontFile)
            ? ""
            : Path.GetFullPath(Environment.ExpandEnvironmentVariables(settings.FontFile.Trim()));
        PortableTextRaster raster = PortableRasterizer.RasterizeText(
            text,
            fontFamily,
            fontFile,
            weight == UiFontWeight.Bold,
            context.PixelSize,
            context.LineHeightPixels,
            baseColor.Red,
            baseColor.Green,
            baseColor.Blue
        );
        Texture2D? texture = raster.Image is null ? null : RasterShared.CreateTexture(raster.Image);
        TextRun run = new(
            texture,
            new Vector2(raster.TextureOffsetX, raster.TextureOffsetY),
            new Vector2(raster.LayoutWidth, raster.LayoutHeight),
            new FloatRect(raster.VisualBounds.X, raster.VisualBounds.Y,
                raster.VisualBounds.Width, raster.VisualBounds.Height)
        );
        LinkedListNode<TextRunKey> node = RunLru.AddFirst(key);
        Runs.Add(key, new TextRunCacheEntry(run, node));
        while (Runs.Count > MaxCachedRuns && RunLru.Last is { } last) {
            RunLru.RemoveLast();
            if (Runs.Remove(last.Value, out TextRunCacheEntry? evicted)) evicted.Run.Texture?.Dispose();
        }
        return run;
    }

    private static Color OpacityTint(Color color) {
        float opacity = color.A / 255f;
        return Color.White * opacity;
    }

    private readonly record struct FloatRect(float X, float Y, float Width, float Height) {
        public static FloatRect Empty => new(0f, 0f, 0f, 0f);
        public Vector2 Location => new(X, Y);
        public Vector2 Size => new(Width, Height);
    }

    private readonly record struct RasterContext(
        int PixelSize,
        int LineHeightPixels,
        RasterShared.Projection Projection
    ) {
        public Vector2 TextureScale => Projection.TextureScale;

        public static RasterContext Create(float scale) {
            RasterShared.Projection projection = RasterShared.Projection.Create();
            float uiScale = HiDpiSupport.UiScale;
            float fontScale = Math.Clamp(
                MicroblocksQolUtilsModule.Settings.FontScalePercent / 100f,
                0.8f,
                1.6f
            );
            float effectiveScale = Math.Max(0.01f, scale) * fontScale;
            float pixelsPerUnitY = projection.PixelsPerUnit.Y;
            int pixelSize = Math.Max(8,
                (int)MathF.Round(BasePixelSize * effectiveScale * pixelsPerUnitY * uiScale));
            int lineHeightPixels = Math.Max(1,
                (int)MathF.Round(BaseLineHeight * effectiveScale * pixelsPerUnitY * uiScale));
            return new RasterContext(pixelSize, lineHeightPixels, projection);
        }

        public Vector2 ToLayout(Vector2 pixels) => pixels * TextureScale;
        public FloatRect ToLayout(FloatRect pixels) => new(
            pixels.X * TextureScale.X,
            pixels.Y * TextureScale.Y,
            pixels.Width * TextureScale.X,
            pixels.Height * TextureScale.Y
        );

        public Vector2 SnapToPixel(Vector2 position) => Projection.SnapToPixel(position);
    }

    private readonly record struct TextRunKey(
        string Text,
        int PixelSize,
        int LineHeightPixels,
        UiFontWeight Weight,
        byte Red,
        byte Green,
        byte Blue
    );

    private sealed record TextRun(
        Texture2D? Texture,
        Vector2 TextureOffsetPixels,
        Vector2 LayoutPixels,
        FloatRect VisualBoundsPixels
    );

    private sealed record TextRunCacheEntry(TextRun Run, LinkedListNode<TextRunKey> Node);
    private readonly record struct TextMetrics(Vector2 LayoutSize, FloatRect VisualBounds);
}
