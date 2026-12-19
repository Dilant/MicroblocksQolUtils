using Microsoft.Xna.Framework;
using Monocle;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class HighSpeedEffects {
    private const int ParticleCapacity = 160;

    private struct Particle {
        public Vector2 Position;
        public Vector2 Velocity;
        public float Life;
        public float MaxLife;
        public float Length;
        public bool Streak;
        public Color Tint;
    }
    private static readonly Particle[] Particles = new Particle[ParticleCapacity];
    private static int particleCursor;

    // Deterministic RNG owned by the effects layer; Calc.Random must stay
    // untouched here or gameplay rolls would depend on this mod's activity.
    private static readonly Random Random = new();

    private static void SpawnTrailParticles(Player player, PlayerFx fx, float speed, float threshold) {
        float excess = MathHelper.Clamp(speed / threshold - 0.5f, 0f, 2f);
        int count = 1 + (int)(excess * 2f);
        for (int i = 0; i < count && i < 5; i++) {
            // Scatter: sparks fly off against the motion with a random radial
            // kick, then drag against the air as they fade.
            Vector2 radial = Calc.AngleToVector(NextFloat() * MathF.PI * 2f, 1f)
                * (40f + 130f * NextFloat());
            Vector2 velocity = -fx.LastDirection * speed * 0.08f + radial;
            bool streak = NextFloat() < 0.3f;
            SpawnParticle(new Particle {
                Position = player.Center + Range(-Vector2.One * 4f, Vector2.One * 4f),
                Velocity = velocity,
                Life = 0.45f + NextFloat() * 0.4f,
                MaxLife = 0.85f,
                Length = streak ? 9f + NextFloat() * 14f : 1.6f + NextFloat(),
                Streak = streak,
                Tint = Color.Lerp(Color.Cyan, Color.White, NextFloat() * 0.7f),
            });
        }
    }

    private static void SpawnImpactSparks(Vector2 centre, Vector2 direction, float power) {
        int count = (int)(18 + 18 * power);
        for (int i = 0; i < count; i++) {
            float angle = NextFloat() * MathF.PI * 2f;
            Vector2 radial = Calc.AngleToVector(angle, 40f + 150f * power * NextFloat());
            SpawnParticle(new Particle {
                Position = centre,
                Velocity = radial - direction * (NextFloat() * 60f),
                Life = 0.3f + NextFloat() * 0.4f,
                MaxLife = 0.7f,
                Length = 1f + NextFloat() * 2f,
                Streak = false,
                Tint = Color.Lerp(Color.Cyan, Color.White, 0.4f + NextFloat() * 0.5f),
            });
        }
    }

    private static void SpawnParticle(Particle particle) {
        Particles[particleCursor] = particle;
        particleCursor = (particleCursor + 1) % ParticleCapacity;
    }

    private static void UpdateParticles(float delta) {
        float drag = MathF.Pow(0.25f, delta);
        for (int i = 0; i < ParticleCapacity; i++) {
            if (Particles[i].Life > 0f) {
                Particles[i].Life -= delta;
                Particles[i].Position += Particles[i].Velocity * delta;
                Particles[i].Velocity *= drag;
            }
        }
    }

    private static void RenderParticles(Color tint) {
        for (int i = 0; i < ParticleCapacity; i++) {
            Particle particle = Particles[i];
            if (particle.Life <= 0f) continue;
            float alpha = MathHelper.Clamp(particle.Life / particle.MaxLife, 0f, 1f);
            alpha *= alpha;
            if (particle.Streak) {
                Vector2 direction = particle.Velocity.LengthSquared() > 1f
                    ? Vector2.Normalize(particle.Velocity) : Vector2.UnitX;
                Draw.Line(particle.Position, particle.Position - direction * particle.Length,
                    particle.Tint * (0.4f * alpha), 1f);
            } else {
                float size = particle.Length * (0.5f + 0.5f * alpha);
                Draw.Rect(particle.Position - Vector2.One * size * 0.5f, size, size, particle.Tint * (0.6f * alpha));
            }
        }
    }

    private static float NextFloat() => (float)Random.NextDouble();

    private static Vector2 Range(Vector2 min, Vector2 max)
        => new(min.X + NextFloat() * (max.X - min.X), min.Y + NextFloat() * (max.Y - min.Y));
}
