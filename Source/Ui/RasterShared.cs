using System.Reflection;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;
using XnaMatrix = Microsoft.Xna.Framework.Matrix;

namespace Celeste.Mod.MicroblocksQolUtils;

/// <summary>
/// Shared texture upload, SpriteBatch state access and raster projection helpers used by
/// the rasterized UI assets, scrolling viewports and system TrueType text.
/// </summary>
internal static class RasterShared {
    private const BindingFlags SpriteBatchFields = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo SpriteBatchBeginCalledField = SpriteBatchField(
        "beginCalled", "_beginCalled");
    private static readonly FieldInfo SpriteBatchTransformMatrixField = SpriteBatchField(
        "transformMatrix", "_transformMatrix");

    public static Texture2D CreateTexture(PortableRasterImage image) {
        Color[] colors = new Color[image.Width * image.Height];
        for (int index = 0; index < colors.Length; index++) {
            int source = index * 4;
            colors[index] = new Color(
                image.BgraPremultiplied[source + 2],
                image.BgraPremultiplied[source + 1],
                image.BgraPremultiplied[source],
                image.BgraPremultiplied[source + 3]
            );
        }
        Texture2D texture = new(Engine.Graphics.GraphicsDevice, image.Width, image.Height);
        texture.SetData(colors);
        return texture;
    }

    public static BaseColor GetBaseColor(Color color) {
        if (color.A == 0) return new BaseColor(255, 255, 255);
        return new BaseColor(
            (byte)Math.Clamp((color.R * 255 + color.A / 2) / color.A, 0, 255),
            (byte)Math.Clamp((color.G * 255 + color.A / 2) / color.A, 0, 255),
            (byte)Math.Clamp((color.B * 255 + color.A / 2) / color.A, 0, 255)
        );
    }

    public static XnaMatrix CurrentTransform() {
        try {
            SpriteBatch spriteBatch = Monocle.Draw.SpriteBatch;
            if ((bool?)SpriteBatchBeginCalledField.GetValue(spriteBatch) == true
                && SpriteBatchTransformMatrixField.GetValue(spriteBatch) is XnaMatrix transform)
                return transform;
        } catch {
            // Fall through to the normal high-resolution UI transform.
        }
        return HiresRenderer.DrawToBuffer ? XnaMatrix.Identity : Engine.ScreenMatrix;
    }

    /// <summary>Reads a private SpriteBatch field by its first matching name.</summary>
    public static FieldInfo SpriteBatchField(params string[] names) {
        Type type = typeof(SpriteBatch);
        foreach (string name in names) {
            FieldInfo? field = type.GetField(name, SpriteBatchFields);
            if (field is not null) return field;
        }
        throw new MissingFieldException(type.FullName, string.Join(" or ", names));
    }

    /// <summary>
    /// Screen-space projection of the active SpriteBatch transform: how many physical pixels
    /// one layout unit covers and the inverse used to snap layout coordinates to pixel centers.
    /// </summary>
    public readonly record struct Projection(
        Vector2 PixelsPerUnit,
        Vector2 TextureScale,
        XnaMatrix Transform,
        XnaMatrix InverseTransform,
        bool ScreenAligned
    ) {
        public static Projection Create() {
            XnaMatrix transform = CurrentTransform();
            bool screenAligned = MathF.Abs(transform.M12) < 0.0001f
                && MathF.Abs(transform.M21) < 0.0001f
                && MathF.Abs(transform.M11) > 0.0001f
                && MathF.Abs(transform.M22) > 0.0001f;
            Vector2 pixelsPerUnit = screenAligned
                ? new Vector2(MathF.Abs(transform.M11), MathF.Abs(transform.M22))
                : Vector2.One;
            Vector2 textureScale = new(1f / pixelsPerUnit.X, 1f / pixelsPerUnit.Y);
            XnaMatrix inverse = screenAligned ? XnaMatrix.Invert(transform) : XnaMatrix.Identity;
            return new Projection(pixelsPerUnit, textureScale, transform, inverse, screenAligned);
        }

        public Vector2 SnapToPixel(Vector2 position) {
            if (!ScreenAligned) return new Vector2(MathF.Round(position.X), MathF.Round(position.Y));
            Vector2 pixel = Vector2.Transform(position, Transform);
            pixel = new Vector2(MathF.Round(pixel.X), MathF.Round(pixel.Y));
            return Vector2.Transform(pixel, InverseTransform);
        }
    }

    public readonly record struct BaseColor(byte Red, byte Green, byte Blue);
}
