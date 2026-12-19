using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class MiniMapRenderer {
    private static Color RoomColor(int index) {
        float hue = index * 0.61803398875f % 1f;
        return Hsv(hue, 0.58f, 0.92f);
    }

    private static Color Hsv(float hue, float saturation, float value) {
        float scaled = hue * 6f;
        int sector = (int)MathF.Floor(scaled);
        float fraction = scaled - sector;
        float low = value * (1f - saturation);
        float falling = value * (1f - saturation * fraction);
        float rising = value * (1f - saturation * (1f - fraction));
        (float red, float green, float blue) = (sector % 6) switch {
            0 => (value, rising, low),
            1 => (falling, value, low),
            2 => (low, value, rising),
            3 => (low, falling, value),
            4 => (rising, low, value),
            _ => (value, low, falling)
        };
        return new Color(red, green, blue);
    }

    private static Vector2 ClampToEdge(Vector2 point, Vector2 center, float radius, MiniMapShape shape) {
        Vector2 delta = point - center;
        if (delta.LengthSquared() < 0.0001f) return center;
        if (shape == MiniMapShape.Circle) return center + Vector2.Normalize(delta) * radius;
        float factor = radius / Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
        return center + delta * factor;
    }

    private static bool Inside(Vector2 point, Vector2 center, float radius, MiniMapShape shape) {
        Vector2 delta = point - center;
        return shape == MiniMapShape.Circle
            ? delta.LengthSquared() <= radius * radius
            : Math.Abs(delta.X) <= radius && Math.Abs(delta.Y) <= radius;
    }

    private static bool TryClipLine(
        ref Vector2 from,
        ref Vector2 to,
        Vector2 center,
        float radius,
        MiniMapShape shape
    ) {
        if (shape == MiniMapShape.Square)
            return ClipToSquare(ref from, ref to, center, radius);

        Vector2 localFrom = from - center;
        Vector2 delta = to - from;
        float a = Vector2.Dot(delta, delta);
        if (a < 0.0001f) return localFrom.LengthSquared() <= radius * radius;
        float b = 2f * Vector2.Dot(localFrom, delta);
        float c = Vector2.Dot(localFrom, localFrom) - radius * radius;
        float discriminant = b * b - 4f * a * c;
        bool fromInside = c <= 0f;
        bool toInside = (to - center).LengthSquared() <= radius * radius;
        if (fromInside && toInside) return true;
        if (discriminant < 0f) return false;
        float root = MathF.Sqrt(discriminant);
        float first = (-b - root) / (2f * a);
        float second = (-b + root) / (2f * a);
        float start = Math.Clamp(Math.Min(first, second), 0f, 1f);
        float end = Math.Clamp(Math.Max(first, second), 0f, 1f);
        if (end <= start) return false;
        Vector2 original = from;
        from = original + delta * start;
        to = original + delta * end;
        return true;
    }

    private static bool ClipToSquare(ref Vector2 from, ref Vector2 to, Vector2 center, float radius) {
        Vector2 delta = to - from;
        float t0 = 0f;
        float t1 = 1f;
        float left = center.X - radius;
        float right = center.X + radius;
        float top = center.Y - radius;
        float bottom = center.Y + radius;
        if (!ClipTest(-delta.X, from.X - left, ref t0, ref t1)
            || !ClipTest(delta.X, right - from.X, ref t0, ref t1)
            || !ClipTest(-delta.Y, from.Y - top, ref t0, ref t1)
            || !ClipTest(delta.Y, bottom - from.Y, ref t0, ref t1)) return false;
        Vector2 original = from;
        from = original + delta * t0;
        to = original + delta * t1;
        return true;
    }

    private static bool ClipTest(float p, float q, ref float t0, ref float t1) {
        if (Math.Abs(p) < 0.0001f) return q >= 0f;
        float ratio = q / p;
        if (p < 0f) {
            if (ratio > t1) return false;
            if (ratio > t0) t0 = ratio;
        } else {
            if (ratio < t0) return false;
            if (ratio < t1) t1 = ratio;
        }
        return true;
    }

    private static Color CompositeOver(Color source, Color destination) {
        float inverseAlpha = 1f - source.A / 255f;
        return new Color(
            (byte)Math.Clamp(source.R + destination.R * inverseAlpha, 0f, 255f),
            (byte)Math.Clamp(source.G + destination.G * inverseAlpha, 0f, 255f),
            (byte)Math.Clamp(source.B + destination.B * inverseAlpha, 0f, 255f),
            255
        );
    }

    private static Color AdaptiveForeground(Color background) {
        float luminance = RelativeLuminance(background);
        float whiteContrast = 1.05f / (luminance + 0.05f);
        float darkContrast = (luminance + 0.05f) / 0.05f;
        return whiteContrast >= darkContrast
            ? new Color(238, 244, 248)
            : new Color(28, 34, 39);
    }

    private static float RelativeLuminance(Color color) =>
        0.2126f * LinearChannel(color.R)
        + 0.7152f * LinearChannel(color.G)
        + 0.0722f * LinearChannel(color.B);

    private static float LinearChannel(byte channel) {
        float value = channel / 255f;
        return value <= 0.04045f
            ? value / 12.92f
            : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }
}
