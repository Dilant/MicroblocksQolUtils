using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

internal readonly record struct MaterialRect(float X, float Y, float Width, float Height) {
    public Vector2 Center => new(X + Width / 2f, Y + Height / 2f);
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public bool Contains(Vector2 point) => MaterialUi.Contains(point, X, Y, Width, Height);

    public MaterialRect Inset(float all) => Inset(all, all, all, all);

    public MaterialRect Inset(float horizontal, float vertical) =>
        Inset(horizontal, vertical, horizontal, vertical);

    public MaterialRect Inset(float left, float top, float right, float bottom) => new(
        X + left,
        Y + top,
        Math.Max(0f, Width - left - right),
        Math.Max(0f, Height - top - bottom)
    );

    public MaterialRect Offset(float x, float y) => new(X + x, Y + y, Width, Height);

}
