using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

internal sealed class MaterialMotionController : IDisposable {
    private readonly Dictionary<string, MaterialInteractionState> states = new(StringComparer.Ordinal);
    private string? capturedKey;
    private int frame;

    public void Update(IEnumerable<MaterialInteractionTarget> targets) {
        frame++;
        Vector2 mouse = MaterialTouch.Position;
        List<MaterialInteractionTarget> current = targets.ToList();

        if (MaterialTouch.PressedLeftButton) {
            capturedKey = current
                .Where(target => target.Enabled && target.Bounds.Contains(mouse))
                .OrderBy(target => target.Bounds.Width * target.Bounds.Height)
                .Select(target => target.Key)
                .FirstOrDefault();
            if (capturedKey is not null) State(capturedKey).BeginRipple(mouse);
        }

        foreach (MaterialInteractionTarget target in current) {
            MaterialInteractionState state = State(target.Key);
            state.LastSeenFrame = frame;
            bool hovered = target.Enabled && target.Bounds.Contains(mouse);
            bool pressed = target.Enabled && capturedKey == target.Key && MaterialTouch.CheckLeftButton;
            state.Update(hovered, pressed, target.Focused, Engine.RawDeltaTime);
        }

        foreach (MaterialInteractionState state in states.Values.Where(state => state.LastSeenFrame != frame))
            state.Update(false, false, false, Engine.RawDeltaTime);

        if (MaterialTouch.ReleasedLeftButton || !MaterialTouch.CheckLeftButton) capturedKey = null;
        if (states.Count > 512) {
            foreach (string key in states
                .Where(pair => frame - pair.Value.LastSeenFrame > 120 && pair.Value.IsIdle)
                .Select(pair => pair.Key)
                .ToArray()) {
                states[key].Dispose();
                states.Remove(key);
            }
        }
    }

    public float Emphasis(string key) {
        MaterialInteractionState state = State(key);
        return Math.Max(state.Focus, Math.Max(state.Hover * 0.78f, state.Pressed));
    }

    public void RenderStateLayer(string key, MaterialRect rect, float radius, Color color, float alpha = 1f) {
        MaterialInteractionState state = State(key);
        float stateAlpha = state.Hover * 0.075f + state.Pressed * 0.085f + state.Focus * 0.035f;
        if (stateAlpha > 0.001f) {
            MaterialUi.RoundedRect(rect.X, rect.Y, rect.Width, rect.Height, radius,
                color * (alpha * stateAlpha));
        }
        if (state.RippleOpacity <= 0.001f) return;
        float maximumRadius = MaxDistanceToCorner(state.RippleOrigin, rect);
        float progress = Ease.CubeOut(Math.Clamp(state.RippleProgress, 0f, 1f));
        state.RenderRipple(rect, radius, Math.Max(2f, maximumRadius * progress),
            color, alpha * state.RippleOpacity * 0.14f);
    }

    public void Pulse(string key, Vector2 origin) => State(key).BeginRipple(origin);

    public void Dispose() {
        foreach (MaterialInteractionState state in states.Values) state.Dispose();
        states.Clear();
        capturedKey = null;
    }

    private MaterialInteractionState State(string key) {
        if (states.TryGetValue(key, out MaterialInteractionState? state)) return state;
        state = new MaterialInteractionState();
        states[key] = state;
        return state;
    }

    private static float MaxDistanceToCorner(Vector2 point, MaterialRect rect) {
        float x = Math.Max(Math.Abs(point.X - rect.X), Math.Abs(point.X - rect.Right));
        float y = Math.Max(Math.Abs(point.Y - rect.Y), Math.Abs(point.Y - rect.Bottom));
        return MathF.Sqrt(x * x + y * y);
    }

    private sealed class MaterialInteractionState : IDisposable {
        private Texture2D? rippleTexture;
        private Color[] ripplePixels = [];
        public float Hover { get; private set; }
        public float Pressed { get; private set; }
        public float Focus { get; private set; }
        public float RippleProgress { get; private set; } = 1f;
        public float RippleOpacity { get; private set; }
        public Vector2 RippleOrigin { get; private set; }
        public int LastSeenFrame { get; set; }
        public bool IsIdle => Hover <= 0.001f && Pressed <= 0.001f && Focus <= 0.001f
            && RippleOpacity <= 0.001f;

        public void BeginRipple(Vector2 origin) {
            RippleOrigin = origin;
            RippleProgress = 0f;
            RippleOpacity = 1f;
            Pressed = Math.Max(Pressed, 0.35f);
        }

        public void Update(bool hovered, bool pressed, bool focused, float deltaTime) {
            Hover = Smooth(Hover, hovered ? 1f : 0f, hovered ? 18f : 12f, deltaTime);
            Pressed = Smooth(Pressed, pressed ? 1f : 0f, pressed ? 26f : 18f, deltaTime);
            Focus = Smooth(Focus, focused ? 1f : 0f, 11f, deltaTime);
            RippleProgress = Math.Min(1f, RippleProgress + deltaTime * (pressed ? 2.6f : 3.8f));
            if (!pressed && RippleProgress >= 0.72f)
                RippleOpacity = Math.Max(0f, RippleOpacity - deltaTime * 5.5f);
            if (RippleOpacity <= 0f && rippleTexture is not null) ReleaseRippleTexture();
        }

        public void RenderRipple(MaterialRect rect, float cornerRadius, float rippleRadius,
            Color color, float alpha) {
            int width = Math.Max(1, (int)MathF.Round(rect.Width));
            int height = Math.Max(1, (int)MathF.Round(rect.Height));
            EnsureRippleTexture(width, height);

            float centerX = RippleOrigin.X - rect.X;
            float centerY = RippleOrigin.Y - rect.Y;
            float softness = Math.Clamp(rippleRadius * 0.16f, 14f, 34f);
            float innerEdge = Math.Max(0f, rippleRadius - softness * 0.55f);
            float outerEdge = rippleRadius + softness * 0.45f;
            float roundedRadius = Math.Clamp(cornerRadius, 0f, Math.Min(width, height) / 2f);

            for (int y = 0; y < height; y++) {
                float py = y + 0.5f;
                for (int x = 0; x < width; x++) {
                    float px = x + 0.5f;
                    float dx = px - centerX;
                    float dy = py - centerY;
                    float distance = MathF.Sqrt(dx * dx + dy * dy);
                    float ripple = 1f - SmoothStep(innerEdge, outerEdge, distance);
                    float clip = RoundedCoverage(px, py, width, height, roundedRadius);
                    float centerFade = MathHelper.Lerp(0.76f, 1f,
                        1f - Math.Clamp(distance / Math.Max(1f, rippleRadius), 0f, 1f));
                    byte value = (byte)Math.Clamp((int)MathF.Round(
                        ripple * clip * centerFade * 255f), 0, 255);
                    ripplePixels[y * width + x] = new Color(value, value, value, value);
                }
            }

            rippleTexture!.SetData(ripplePixels);
            Draw.SpriteBatch.Draw(rippleTexture,
                new Rectangle((int)MathF.Round(rect.X), (int)MathF.Round(rect.Y), width, height),
                color * alpha);
        }

        public void Dispose() => ReleaseRippleTexture();

        private void EnsureRippleTexture(int width, int height) {
            if (rippleTexture is { IsDisposed: false }
                && rippleTexture.Width == width && rippleTexture.Height == height) return;
            ReleaseRippleTexture();
            rippleTexture = new Texture2D(Engine.Graphics.GraphicsDevice, width, height);
            ripplePixels = new Color[width * height];
        }

        private void ReleaseRippleTexture() {
            rippleTexture?.Dispose();
            rippleTexture = null;
            ripplePixels = [];
        }

        private static float RoundedCoverage(float x, float y, float width, float height, float radius) {
            if (radius <= 0f) return 1f;
            float nearestX = Math.Clamp(x, radius, width - radius);
            float nearestY = Math.Clamp(y, radius, height - radius);
            float dx = x - nearestX;
            float dy = y - nearestY;
            float distance = MathF.Sqrt(dx * dx + dy * dy);
            return 1f - SmoothStep(radius - 0.75f, radius + 0.75f, distance);
        }

        private static float SmoothStep(float from, float to, float value) {
            if (to <= from) return value >= to ? 1f : 0f;
            float amount = Math.Clamp((value - from) / (to - from), 0f, 1f);
            return amount * amount * (3f - 2f * amount);
        }

        private static float Smooth(float value, float target, float speed, float deltaTime) {
            float amount = 1f - MathF.Exp(-speed * Math.Max(0f, deltaTime));
            return MathHelper.Lerp(value, target, amount);
        }
    }
}
