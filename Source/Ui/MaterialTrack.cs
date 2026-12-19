namespace Celeste.Mod.MicroblocksQolUtils;

internal readonly record struct MaterialTrack(float Value, bool Flexible) {
    public static MaterialTrack Fixed(float pixels) => new(Math.Max(0f, pixels), false);
    public static MaterialTrack Flex(float weight = 1f) => new(Math.Max(0.001f, weight), true);
}
