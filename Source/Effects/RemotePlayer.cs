using Microsoft.Xna.Framework;

namespace Celeste.Mod.MicroblocksQolUtils;

public readonly record struct RemotePlayer(
    int Id,
    string Name,
    Vector2 Position,
    string Room,
    Color Color
);
