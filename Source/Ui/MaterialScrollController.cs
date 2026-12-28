using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed class MaterialScrollController {
    public float Offset { get; private set; }
    public float Target { get; private set; }

    public void Update(float maximum) {
        maximum = Math.Max(0f, maximum);
        Target = Math.Clamp(Target, 0f, maximum);
        float speed = Math.Max(420f, Math.Abs(Target - Offset) * 10f);
        Offset = Calc.Approach(Offset, Target, speed * Engine.RawDeltaTime);
        Offset = Math.Clamp(Offset, 0f, maximum);
    }

    public void Scroll(float pixels, float maximum) {
        Target = Math.Clamp(Target + pixels, 0f, Math.Max(0f, maximum));
    }

    public void EnsureVisible(float top, float bottom, float viewportHeight, float maximum) {
        if (top < Target) Target = top;
        else if (bottom > Target + viewportHeight) Target = bottom - viewportHeight;
        Target = Math.Clamp(Target, 0f, Math.Max(0f, maximum));
    }

    public void Reset() {
        Offset = 0f;
        Target = 0f;
    }

    public void Restore(float offset) {
        Offset = Target = Math.Max(0f, offset);
    }
}
