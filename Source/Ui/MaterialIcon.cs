using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>
/// Rasterizes embedded Material Symbols with the portable Rust vector path
/// rasterizer at their final physical size, then uploads and draws 1:1.
/// </summary>
internal static class MaterialIcon {
    private const string ResourcePrefix = "Celeste.Mod.MicroblocksQolUtils.MaterialSymbols.Rounded.";
    private static readonly Dictionary<(string Name, int PixelSize, byte Red, byte Green, byte Blue), Texture2D?> Textures = [];
    private static readonly HashSet<string> ReportedFailures = new(StringComparer.OrdinalIgnoreCase);

    public static void Draw(string name, Vector2 center, float size, Color color, float alpha = 1f) {
        if (size <= 0f || alpha <= 0f) return;
        RasterContext context = RasterContext.Create(size);
        Color finalColor = color * alpha;
        RasterShared.BaseColor baseColor = RasterShared.GetBaseColor(finalColor);
        Texture2D? texture = GetTexture(name, context.PixelSize, baseColor);
        if (texture is null) return;
        Vector2 at = context.SnapToPixel(center - context.LayoutSize / 2f);
        Monocle.Draw.SpriteBatch.Draw(
            texture,
            at,
            null,
            Color.White * (finalColor.A / 255f),
            0f,
            Vector2.Zero,
            context.TextureScale,
            SpriteEffects.None,
            0f
        );
    }

    public static bool Exists(string name) =>
        typeof(MaterialIcon).Assembly.GetManifestResourceInfo(ResourceName(name)) is not null;

    public static void Dispose() {
        foreach (Texture2D? texture in Textures.Values) texture?.Dispose();
        Textures.Clear();
        ReportedFailures.Clear();
    }

    private static Texture2D? GetTexture(string name, int pixelSize, RasterShared.BaseColor color) {
        name = NormalizeName(name);
        if (name.Length == 0) return null;
        var key = (name, pixelSize, color.Red, color.Green, color.Blue);
        if (Textures.TryGetValue(key, out Texture2D? texture)) return texture;
        try {
            Assembly assembly = typeof(MaterialIcon).Assembly;
            using Stream stream = assembly.GetManifestResourceStream(ResourceName(name))
                ?? throw new FileNotFoundException($"Embedded Material Symbol '{name}' was not found.");
            return Textures[key] = RasterShared.CreateTexture(PortableRasterizer.RasterizeSvg(
                stream, pixelSize, color.Red, color.Green, color.Blue));
        } catch (Exception exception) {
            if (ReportedFailures.Add(name)) {
                Logger.Log(LogLevel.Warn, "MicroblocksQolUtils/MaterialIcon",
                    $"Could not load Material Symbol '{name}': {exception.Message}");
            }
            return Textures[key] = null;
        }
    }

    private static string NormalizeName(string name) => name.Trim().Replace(' ', '_');
    private static string ResourceName(string name) => ResourcePrefix + NormalizeName(name) + ".svg";

    private readonly record struct RasterContext(
        int PixelSize,
        Vector2 LayoutSize,
        RasterShared.Projection Projection
    ) {
        public Vector2 TextureScale => Projection.TextureScale;

        public static RasterContext Create(float size) {
            RasterShared.Projection projection = RasterShared.Projection.Create();
            int pixelSize = Math.Max(1,
                (int)MathF.Round(size * projection.PixelsPerUnit.Y * HiDpiSupport.UiScale));
            return new RasterContext(pixelSize,
                new Vector2(pixelSize) * projection.TextureScale, projection);
        }

        public Vector2 SnapToPixel(Vector2 position) => Projection.SnapToPixel(position);
    }
}
