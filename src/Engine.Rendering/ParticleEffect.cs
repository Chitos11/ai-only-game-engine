using System.Numerics;

namespace Engine.Rendering;

/// <summary>One transient draw sample. AgeTicks selects the clip frame, independently for each birth.</summary>
public readonly record struct Particle(Vector2 Position, float Size, Rgba Color, float Rotation, int AgeTicks);

internal readonly record struct ParticleRange(double Min, double Max)
{
    public double At(double u) => Min + (Max - Min) * u;
    public int Integer(double u) => (int)Min + (int)((Max - Min + 1) * u);
}

/// <summary>Immutable, random-access effect. Units are logical pixels, clockwise degrees and game ticks.</summary>
public sealed class ParticleEffect
{
    public const int Limit = 4096;
    public string Name { get; }
    public int Count { get; }
    public int MaxLife => (int)Life.Max;
    public int Interval { get; }
    public int Peak => Interval == 0 ? Count : Count * (1 + (MaxLife - 1) / Interval);
    internal ParticleRange Life { get; }
    internal ParticleRange Speed { get; init; }
    internal ParticleRange Angle { get; init; }
    internal ParticleRange Rotation { get; init; }
    internal ParticleRange Spin { get; init; }
    internal ParticleRange StartSize { get; init; }
    internal ParticleRange? EndSize { get; init; }
    internal Rgba StartColor { get; init; }
    internal Rgba EndColor { get; init; }
    internal Ease SizeCurve { get; init; }
    internal Ease ColorCurve { get; init; }
    internal double Gravity { get; init; }
    internal double Drag { get; init; }
    internal double Radius { get; init; }
    internal double Width { get; init; }
    internal double Height { get; init; }
    internal Shape Kind { get; init; }
    internal string? Region { get; init; }
    internal string? Clip { get; init; }

    internal ParticleEffect(string name, int count, ParticleRange life, int interval) =>
        (Name, Count, Life, Interval) = (name, count, life, interval);

    // Conservative local half-extents. BackOut can overshoot the end size by less than 10%.
    public (double X, double Y) Extents
    {
        get
        {
            double reach = MaxLife * Speed.Max / (1 + Drag * MaxLife)
                + Math.Max(StartSize.Max, EndSize?.Max ?? StartSize.Max) * 1.1 / Math.Sqrt(2);
            return (Radius + Width / 2 + reach, Radius + Height / 2 + reach + Math.Abs(Gravity) * MaxLife * MaxLife / 2);
        }
    }

    // A fixed counter per (generation, particle, channel). No mutable generator or data-dependent draws.
    private static ulong Mix(ulong x)
    {
        unchecked
        {
            x = (x ^ (x >> 30)) * 0xbf58476d1ce4e5b9UL;
            x = (x ^ (x >> 27)) * 0x94d049bb133111ebUL;
            return x ^ (x >> 31);
        }
    }

    private static double Unit(ulong key, uint channel) =>
        (Mix(unchecked(key + 0x9e3779b97f4a7c15UL * channel)) >> 32) * (1d / 4294967296d);

    // Both endpoints are offsets from StartTick. Keep them integral even beyond 2^53.
    private bool Window(in ParticleEmitter emitter, long tick, out long first, out long last)
    {
        first = last = 0;
        if (emitter.Name == null) return false;
        if (emitter.Name != Name) throw new ArgumentException($"Expected particle '{Name}'.");
        long elapsed = tick - emitter.StartTick;
        if (elapsed < 0 || emitter.StopTick == emitter.StartTick) return false;
        if (Interval == 0) return elapsed < MaxLife;
        long end = emitter.StopTick is long stop ? Math.Min(tick, stop - 1) - emitter.StartTick : elapsed;
        first = elapsed < MaxLife ? 0 : (elapsed - MaxLife) / Interval + 1;
        last = end / Interval;
        return first <= last;
    }

    public bool Finished(in ParticleEmitter emitter, long tick)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        if (emitter.Name == null) return true;
        if (tick < emitter.StartTick) return false;
        if (Interval != 0 && (emitter.StopTick == null || tick < emitter.StopTick)) return false;
        if (!Window(emitter, tick, out long first, out long last)) return true;
        // For variable lifetimes a generation may die before the upper bound.
        if (Life.Min == Life.Max) return false;
        for (long g = first; ; g++)
        {
            int age = (int)(tick - emitter.StartTick - g * Interval);
            ulong key = Generation(emitter.Seed, g);
            for (uint i = 0; i < Count; i++)
                if (age < Life.Integer(Unit(key ^ i, 1))) return false;
            if (g == last) return true;
        }
    }

    private static ulong Generation(uint seed, long generation) => Mix((ulong)generation ^ Mix(seed));

    /// <summary>Oldest first. Supply space for Peak. Passing a center moves all existing pieces together.</summary>
    public int Sample(in ParticleEmitter emitter, long tick, double fraction, Span<Particle> output, Vector2? center = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        if (!(fraction >= 0 && fraction <= 1)) throw new ArgumentOutOfRangeException(nameof(fraction));
        if (fraction == 1) { tick = checked(tick + 1); fraction = 0; }
        if (!Window(emitter, tick, out long first, out long last)) return 0;
        if (output.Length < Peak) throw new ArgumentException("Provide a buffer of at least Peak particles.");
        var origin = center ?? emitter.Position;
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(center));
        int n = 0;
        for (long g = first; ; g++)
        {
            int age = (int)(tick - emitter.StartTick - g * Interval);
            ulong start = Generation(emitter.Seed, g);
            for (uint i = 0; i < Count; i++)
            {
                ulong key = start ^ i;
                int life = Life.Integer(Unit(key, 1));
                if (age >= life) continue;
                output[n++] = Piece(origin, emitter.Direction, key, life, age, fraction);
            }
            if (g == last) return n; // last can be long.MaxValue.
        }
    }

    private Particle Piece(Vector2 origin, float direction, ulong key, int life, int age, double fraction)
    {
        double t = age + fraction;
        double progress = life == 1 ? 0 : Math.Min(1, t / (life - 1));
        double u = Unit(key, 2), v = Unit(key, 3);
        Vector2 offset = Radius > 0
            ? ParticleAngles.Vector(u * 360) * (float)(Math.Sqrt(v) * Radius)
            : new((float)((u - .5) * Width), (float)((v - .5) * Height));
        var axis = ParticleAngles.Vector(direction % 360d + Angle.At(Unit(key, 4)));
        double distance = Speed.At(Unit(key, 5)) * t / (1 + Drag * t);
        var position = new Vector2((float)(origin.X + (double)offset.X + axis.X * distance),
            (float)(origin.Y + (double)offset.Y + axis.Y * distance + Gravity * t * t / 2));
        double from = StartSize.At(Unit(key, 6)), to = EndSize?.At(Unit(key, 7)) ?? from;
        float size = (float)Math.Max(0, from + (to - from) * Easing.Sample(SizeCurve, progress));
        double color = Easing.Sample(ColorCurve, progress);
        static byte Channel(byte a, byte b, double f) => (byte)Math.Clamp(a + (b - a) * f + .5, 0, 255);
        var rgba = new Rgba(Channel(StartColor.R, EndColor.R, color), Channel(StartColor.G, EndColor.G, color),
            Channel(StartColor.B, EndColor.B, color), Channel(StartColor.A, EndColor.A, color));
        float rotation = (float)(Rotation.At(Unit(key, 8)) + Spin.At(Unit(key, 9)) * t);
        return new(position, size, rgba, rotation, age);
    }

    public void Record(Frame2D frame, ReadOnlySpan<Particle> pieces, int tickRate) =>
        frame.RecordParticles(this, pieces, tickRate);
}
