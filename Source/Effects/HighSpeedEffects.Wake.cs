using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class HighSpeedEffects {
    // The wake field resolution matches the level buffer 1:1.
    private const int FieldWidth = 320;
    private const int FieldHeight = 180;

    // Wake band shaping: a fresh segment wears a thin tight band hugging the
    // path; as it ages the band travels outward (radius grows), widens and
    // fades. Everything is a direct function of segment age, so the field is
    // born behind the player and shrinks away — nothing propagates forward.
    private const float WakeRadiusBase = 5f;
    private const float WakeRadiusGrowth = 58f;
    private const float WakeBandBase = 4.5f;
    private const float WakeBandGrow = 6f;
    private const float WakePushScale = 0.6f;
    private const float WakeForwardCut = 0.45f;

    // The field texture: R/G carry the displacement vector around the neutral
    // 0.5, B carries the (blurred, peak-normalized) wake strength that drives
    // the shader's graded blur, aberration and brightness.
    private static readonly float[] WakeVecX = new float[FieldWidth * FieldHeight];
    private static readonly float[] WakeVecY = new float[FieldWidth * FieldHeight];
    private static readonly float[] WakeStrength = new float[FieldWidth * FieldHeight];
    private static readonly float[] ScratchField = new float[FieldWidth * FieldHeight];
    private static readonly Color[] FieldPixels = new Color[FieldWidth * FieldHeight];
    private static Texture2D? fieldTexture;

    // Render-resolution scratch for the shader output.
    private static RenderTarget2D? screenWork;
    // The player rendered alone into transparency — its alpha channel is the
    // exact wake-avoidance mask (follows the current animation frame).
    private static RenderTarget2D? playerMaskRT;
    private const int PlayerMaskSize = 64;
    private static int screenWidth;
    private static int screenHeight;

    private static Effect? wakeEffect;

    // Peak wake strength from the last field build; gates the post pass so it
    // follows the wake's own fade-out instead of the player's speed.
    private static float fieldActivity;

    // The wake, computed analytically from the trail every frame. Each segment
    // contributes a capsule band: the set of pixels at distance ~radius(age)
    // from the segment, pushed radially outward. Bands from neighbouring
    // segments overlap into a continuous wave front; the forward half of every
    // band is cut away so the wake opens backward and can never overtake the
    // player, and when the player stops the trail ages out and the whole wake
    // shrinks away — no propagation, no damping, no absorbing borders.
    private static void BuildWakeField(Level? level) {
        if (level is null) return;
        fieldTexture ??= new Texture2D(Engine.Instance.GraphicsDevice, FieldWidth, FieldHeight);

        Array.Clear(WakeVecX);
        Array.Clear(WakeVecY);
        Array.Clear(WakeStrength);

        Vector2 camera = level.Camera.Position;
        float threshold = MathF.Max(1f, Settings.HighSpeedThreshold);
        float intensity = Intensity;
        List<Entity> players = level.Tracker.GetEntities<Player>();
        float peakStrength = 0f;

        foreach (Entity entity in players) {
            Player player = (Player)entity;
            PlayerFx fx = Fx.GetOrCreateValue(player);
            // Speed is only the *generation* condition: segments that were fast
            // enough keep rendering while they age out, so the wake fades with
            // its own curve instead of being gated by the player's current heat.
            if (fx.Count < 2) continue;
            for (int i = 0; i < fx.Count - 1; i++) {
                Vector2 newer = fx.Positions[(fx.Head - 1 - i + TrailSamples * 2) % TrailSamples];
                Vector2 older = fx.Positions[(fx.Head - 2 - i + TrailSamples * 2) % TrailSamples];
                Vector2 segment = newer - older;
                float segmentLength = segment.Length();
                if (segmentLength < 2f) continue;
                Vector2 direction = segment / segmentLength;

                float speed = fx.Speeds[(fx.Head - 1 - i + TrailSamples * 2) % TrailSamples];
                float speedFactor = MathHelper.Clamp(speed / threshold - 0.5f, 0f, 2f);
                if (speedFactor <= 0.03f) continue;
                float age = i / (float)(fx.Count - 1);
                float radius = WakeRadiusBase + WakeRadiusGrowth * age;
                float band = WakeBandBase + WakeBandGrow * (1f - age);
                float reach = radius + band;
                float fade = MathF.Pow(1f - age, 1.6f) * speedFactor * WakePushScale * intensity;

                float minX = MathF.Min(newer.X, older.X) - reach;
                float maxX = MathF.Max(newer.X, older.X) + reach;
                float minY = MathF.Min(newer.Y, older.Y) - reach;
                float maxY = MathF.Max(newer.Y, older.Y) + reach;
                int x0 = Math.Max(0, (int)(minX - camera.X));
                int x1 = Math.Min(FieldWidth - 1, (int)(maxX - camera.X));
                int y0 = Math.Max(0, (int)(minY - camera.Y));
                int y1 = Math.Min(FieldHeight - 1, (int)(maxY - camera.Y));
                if (x0 > x1 || y0 > y1) continue;
                float segmentLengthSquared = segmentLength * segmentLength;

                for (int y = y0; y <= y1; y++) {
                    for (int x = x0; x <= x1; x++) {
                        Vector2 pixel = new(x + camera.X, y + camera.Y);
                        // Closest point on the segment, then the capsule band test.
                        float t = MathHelper.Clamp(Vector2.Dot(pixel - older, segment) / segmentLengthSquared, 0f, 1f);
                        Vector2 closest = older + segment * t;
                        Vector2 offset = pixel - closest;
                        float distance = offset.Length();
                        float fromBand = MathF.Abs(distance - radius);
                        if (fromBand > band) continue;
                        float bandShape = 1f - fromBand / band;
                        if (bandShape <= 0f || distance < 0.01f) continue;
                        // Rounded band profile so the wave edges taper smoothly.
                        bandShape = bandShape * bandShape * (3f - 2f * bandShape);
                        Vector2 radial = offset / distance;
                        // Cut away the forward half: the wake only opens backward.
                        float forwardness = radial.X * direction.X + radial.Y * direction.Y;
                        if (forwardness >= WakeForwardCut) continue;
                        float cut = forwardness <= 0.1f
                            ? 1f
                            : 1f - (forwardness - 0.1f) / (WakeForwardCut - 0.1f);
                        float amplitude = fade * bandShape * cut;
                        if (amplitude <= 0.004f) continue;
                        int index = y * FieldWidth + x;
                        WakeVecX[index] += radial.X * amplitude;
                        WakeVecY[index] += radial.Y * amplitude;
                        float strength = MathHelper.Clamp(amplitude / (WakePushScale * intensity), 0f, 1f);
                        if (strength > WakeStrength[index]) {
                            WakeStrength[index] = strength;
                            if (strength > peakStrength) peakStrength = strength;
                        }
                    }
                }
            }
        }

        // Every player is punched back out (even from other players' wakes) so
        // sprites stay crisp.
        for (int p = 0; p < players.Count; p++) {
            Player player = (Player)players[p];
            Vector2 local = player.Center - camera;
            int x0 = Math.Max(0, (int)(local.X - 17f));
            int x1 = Math.Min(FieldWidth - 1, (int)(local.X + 17f));
            int y0 = Math.Max(0, (int)(local.Y - 17f));
            int y1 = Math.Min(FieldHeight - 1, (int)(local.Y + 17f));
            for (int y = y0; y <= y1; y++) {
                for (int x = x0; x <= x1; x++) {
                    float distance = MathF.Sqrt((x - local.X) * (x - local.X) + (y - local.Y) * (y - local.Y));
                    float falloff = MathHelper.Clamp(distance / 16f, 0f, 1f);
                    if (falloff >= 1f) continue;
                    falloff = falloff * falloff * (3f - 2f * falloff);
                    int index = y * FieldWidth + x;
                    WakeVecX[index] *= falloff;
                    WakeVecY[index] *= falloff;
                    WakeStrength[index] *= falloff;
                }
            }
        }

        // Blur the strength so the shader's graded blur and fringes ease in over
        // a wide slope; normalize against the surviving peak because the blur
        // dilutes it, otherwise the heavy tier never reaches its threshold.
        BlurStrength(8);
        float blurredPeak = 0f;
        for (int index = 0; index < WakeStrength.Length; index++)
            if (WakeStrength[index] > blurredPeak) blurredPeak = WakeStrength[index];
        float normalize = blurredPeak > 0.01f ? 1f / blurredPeak : 0f;
        for (int index = 0; index < FieldPixels.Length; index++) {
            FieldPixels[index] = new Color(new Vector4(
                0.5f + WakeVecX[index],
                0.5f + WakeVecY[index],
                MathHelper.Clamp(WakeStrength[index] * normalize, 0f, 1f),
                1f));
        }
        fieldActivity = peakStrength;
        fieldTexture.SetData(FieldPixels);
    }

    // Separable box blur over the wake strength, in place.
    private static void BlurStrength(int radius) {
        int width = FieldWidth, height = FieldHeight;
        Span<float> scratch = ScratchField;
        int window = radius * 2 + 1;
        int stride = width;
        for (int y = 0; y < height; y++) {
            int row = y * width;
            float sum = 0f;
            for (int k = -radius; k <= radius; k++)
                sum += WakeStrength[row + Math.Clamp(k, 0, width - 1)];
            for (int x = 0; x < width; x++) {
                scratch[row + x] = sum / window;
                sum -= WakeStrength[row + Math.Clamp(x - radius, 0, width - 1)];
                sum += WakeStrength[row + Math.Clamp(x + radius + 1, 0, width - 1)];
            }
        }
        for (int x = 0; x < width; x++) {
            float sum = 0f;
            for (int k = -radius; k <= radius; k++)
                sum += scratch[Math.Clamp(k, 0, height - 1) * stride + x];
            for (int y = 0; y < height; y++) {
                WakeStrength[y * width + x] = sum / window;
                sum -= scratch[Math.Clamp(y - radius, 0, height - 1) * stride + x];
                sum += scratch[Math.Clamp(y + radius + 1, 0, height - 1) * stride + x];
            }
        }
    }

    private static void RenderWakeInPipeline(Level? level) {
        if (level is null || !Active || fieldActivity <= 0.01f) return;
        if (!Settings.HighSpeedWarp && !Settings.HighSpeedBlur && !Settings.HighSpeedAberration) return;
        GraphicsDevice device = Engine.Instance.GraphicsDevice;
        RenderTarget2D levelBuffer = (RenderTarget2D)GameplayBuffers.Level;
        int width = levelBuffer.Width;
        int height = levelBuffer.Height;
        if (width < 16 || height < 16) return;
        EnsureScreenTargets(device, width, height);

        List<Entity> players = level.Tracker.GetEntities<Player>();
        Player? player = FindFocusPlayer(level)
            ?? (players.Count > 0 ? (Player)players[0] : null);
        if (player is null) return;
        PlayerFx fx = Fx.GetOrCreateValue(player);

        // One shader pass: warp + continuous disk blur + aberration + brightness
        // lift, self-composited over a nearest-neighbour copy of the frame.
        float activity = MathHelper.Clamp(fieldActivity * 1.5f, 0f, 1f);
        float intensity = Intensity;
        Effect effect = GetWakeEffect();
        effect.Parameters["ScreenTex"].SetValue(levelBuffer);
        effect.Parameters["FieldTex"].SetValue(fieldTexture);
        effect.Parameters["ScreenTexel"].SetValue(new Vector2(1f / width, 1f / height));
        effect.Parameters["WarpScale"].SetValue(Settings.HighSpeedWarp ? 0.06f : 0f);
        effect.Parameters["BlurAmount"].SetValue(Settings.HighSpeedBlur ? 1f : 0f);
        // Full blur radius at the wake core, expressed against a 1920-wide
        // frame so the on-screen size is consistent regardless of buffer size.
        effect.Parameters["BlurRadiusUV"].SetValue(20f / 1920f);
        Vector2 direction = ScreenDirection(player, fx);
        float offsetPixels = MathF.Max(1f, (0.2f + 1.1f * activity) * intensity);
        effect.Parameters["CaShift"].SetValue(Settings.HighSpeedAberration
            ? direction * offsetPixels / new Vector2(width, height)
            : Vector2.Zero);
        effect.Parameters["BrightnessLift"].SetValue(Settings.HighSpeedAberration ? 0.60f * activity : 0f);
        // Exact player mask: render the player (current animation frame, hair,
        // facing) into a small transparent texture; the shader samples its
        // alpha so the wake never covers or samples the sprite.
        RenderTarget2D playerMask = playerMaskRT ??= new RenderTarget2D(device, PlayerMaskSize, PlayerMaskSize,
            false, SurfaceFormat.Color, DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
        Vector2 playerLocal = player.Center - level.Camera.Position;
        device.SetRenderTarget(playerMask);
        device.Clear(Color.Transparent);
        // Render through the camera transform shifted so the player lands at
        // the centre of the small mask texture (a plain camera matrix would
        // clip the player outside the texture's top-left 64x64 window).
        Matrix maskMatrix = Matrix.CreateTranslation(
            PlayerMaskSize * 0.5f - playerLocal.X, PlayerMaskSize * 0.5f - playerLocal.Y, 0f) * level.Camera.Matrix;
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.PointClamp,
            DepthStencilState.None, RasterizerState.CullNone, null, maskMatrix);
        player.Render();
        Draw.SpriteBatch.End();
        if (SaveData.Instance.Assists.MirrorMode) playerLocal.X = 320f - playerLocal.X;
        effect.Parameters["PlayerUV"].SetValue(playerLocal / new Vector2(FieldWidth, FieldHeight));
        effect.Parameters["PlayerMaskSpan"].SetValue(
            new Vector2(PlayerMaskSize / (float)FieldWidth, PlayerMaskSize / (float)FieldHeight));
        effect.Parameters["PlayerMaskTex"].SetValue(playerMask);
        bool diagnose = !diagnosedWake;
        diagnosedWake = true;
        device.SetRenderTarget(screenWork);
        Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, BlendState.Opaque, SamplerState.LinearClamp,
            DepthStencilState.None, RasterizerState.CullNone, effect);
        Draw.SpriteBatch.Draw(levelBuffer, new Rectangle(0, 0, width, height), Color.White);
        Draw.SpriteBatch.End();
        Color[]? work = diagnose ? ReadTargetCentre(screenWork!) : null;

        // Write the processed frame back into the level buffer; the vanilla
        // composite (or MotionSmoothing's) then carries it to the screen.
        device.SetRenderTarget(levelBuffer);
        BeginSprite(BlendState.Opaque, SamplerState.LinearClamp);
        Draw.SpriteBatch.Draw(screenWork, new Rectangle(0, 0, width, height), Color.White);
        Draw.SpriteBatch.End();
        if (diagnose) {
            Color[] after = ReadTargetCentre(levelBuffer);
            Logger.Log(LogLevel.Info, "MicroblocksQolUtils",
                $"wakediag: level={width}x{height} motionSmoothing={MotionSmoothingBridge.Enabled} "
                + $"shaderOut={work![0]} after={after[0]}");
        }
    }

    // One-shot diagnostics when the wake first renders: samples the shader
    // output and the level buffer after the write-back.
    private static bool diagnosedWake;

    private static Color[] ReadTargetCentre(RenderTarget2D target) {
        Color[] centre = new Color[1];
        target.GetData(0, new Rectangle(target.Width / 2, target.Height / 2, 1, 1), centre, 0, 1);
        return centre;
    }

    private static void EnsureScreenTargets(GraphicsDevice device, int width, int height) {
        if (screenWidth == width && screenHeight == height) return;
        screenWork?.Dispose();
        screenWidth = width;
        screenHeight = height;
        Logger.Log(LogLevel.Info, "MicroblocksQolUtils", $"waketargets: {width}x{height}");
        screenWork = new RenderTarget2D(device, width, height, false, SurfaceFormat.Color,
            DepthFormat.None, 0, RenderTargetUsage.DiscardContents);
    }

    private static Effect GetWakeEffect() {
        if (wakeEffect is { } effect) return effect;
        using Stream stream = typeof(HighSpeedEffects).Assembly
            .GetManifestResourceStream("Celeste.Mod.MicroblocksQolUtils.Effects.HighSpeedWake.fxb")
            ?? throw new InvalidOperationException("Embedded HighSpeedWake.fxb is missing");
        using MemoryStream memory = new();
        stream.CopyTo(memory);
        wakeEffect = new Effect(Engine.Instance.GraphicsDevice, memory.ToArray());
        return wakeEffect;
    }

    private static void BeginSprite(BlendState blend, SamplerState sampler)
        => Draw.SpriteBatch.Begin(SpriteSortMode.Deferred, blend, sampler,
            DepthStencilState.None, RasterizerState.CullNone);

    private static Vector2 ScreenDirection(Player player, PlayerFx fx) {
        Vector2 direction = player.Speed.LengthSquared() > 1f ? Vector2.Normalize(player.Speed) : fx.LastDirection;
        if (SaveData.Instance?.Assists.MirrorMode == true) direction.X = -direction.X;
        return direction;
    }
}
