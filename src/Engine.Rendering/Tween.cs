using System.Drawing;
using System.Numerics;
using System.Text.Json.Serialization;

namespace Engine.Rendering;

/// <summary>Plain channels that round-trip through a scene or snapshot, including alpha.</summary>
[method: JsonConstructor]
public readonly record struct Rgba(byte R, byte G, byte B, byte A = 255)
{
    public static implicit operator Color(Rgba value) => Color.FromArgb(value.A, value.R, value.G, value.B);
    public static implicit operator Rgba(Color value) => new(value.R, value.G, value.B, value.A);
}

public enum TweenLoop { Once, Repeat, PingPong }
public enum Ease { Linear, QuadIn, QuadOut, QuadInOut, CubicIn, CubicOut, CubicInOut, BackOut, BounceOut }

/// <summary>A saved interval, sampled without changing it. Supports float, Vector2, Vector3 and Rgba.</summary>
public readonly struct Tween<T> where T : struct
{
    public T From { get; }
    public T To { get; }
    public long StartTick { get; }
    public long Duration { get; }
    public Ease Curve { get; }
    public TweenLoop Loop { get; }
    [JsonIgnore] public bool Started => Duration != 0;

    [JsonConstructor]
    public Tween(T from, T to, long startTick, long duration, Ease curve = Ease.Linear, TweenLoop loop = TweenLoop.Once)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        if (!Enum.IsDefined(curve)) throw new ArgumentOutOfRangeException(nameof(curve));
        if (!Enum.IsDefined(loop)) throw new ArgumentOutOfRangeException(nameof(loop));
        if (!Finite(from)) throw new ArgumentOutOfRangeException(nameof(from));
        if (!Finite(to)) throw new ArgumentOutOfRangeException(nameof(to));
        if (duration == 0 && startTick == 0 && curve == Ease.Linear && loop == TweenLoop.Once &&
            EqualityComparer<T>.Default.Equals(from, default) && EqualityComparer<T>.Default.Equals(to, default)) return;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(duration);
        _ = checked(startTick + duration);
        (From, To, StartTick, Duration, Curve, Loop) = (from, to, startTick, duration, curve, loop);
    }

    public Tween<T> Retarget(long now, T target, long duration) => new(At(now), target, now, duration, Curve, Loop);

    public T At(long now, double fraction = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        if (!(fraction >= 0 && fraction <= 1)) throw new ArgumentOutOfRangeException(nameof(fraction));
        if (!Started) throw new InvalidOperationException("Initialize the tween before sampling it.");
        if (fraction == 1)
        {
            now = checked(now + 1);
            fraction = 0;
        }
        if (now < StartTick) return From;
        long elapsed = now - StartTick;
        if (Loop == TweenLoop.Once && elapsed >= Duration) return To;
        // Reduce in integer ticks before converting to double. Never double the period.
        bool reverse = Loop == TweenLoop.PingPong && (elapsed / Duration & 1) != 0;
        long phase = elapsed % Duration;
        if (phase == 0 && fraction == 0) return reverse ? To : From;
        double t = (phase + fraction) / Duration;
        return Interpolate(Easing.Sample(Curve, reverse ? 1 - t : t));
    }

    private static bool Finite(T value)
    {
        if (typeof(T) == typeof(float)) return float.IsFinite((float)(object)value);
        if (typeof(T) == typeof(Vector2))
        {
            var v = (Vector2)(object)value;
            return float.IsFinite(v.X) && float.IsFinite(v.Y);
        }
        if (typeof(T) == typeof(Vector3))
        {
            var v = (Vector3)(object)value;
            return float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
        }
        if (typeof(T) == typeof(Rgba)) return true;
        throw new NotSupportedException($"Unsupported tween value '{typeof(T).Name}'.");
    }

    private T Interpolate(double t)
    {
        // Widen before subtracting. Even two finite float endpoints can differ by more than float.MaxValue.
        static float Mix(double a, double b, double t)
        {
            float result = (float)(a + (b - a) * t);
            return float.IsFinite(result) ? result : throw new OverflowException("Tween exceeds float range.");
        }

        static byte Channel(int a, int b, double t) => (byte)Math.Clamp(a + (b - a) * t + .5, 0, 255);

        if (typeof(T) == typeof(float))
            return (T)(object)Mix((float)(object)From, (float)(object)To, t);
        if (typeof(T) == typeof(Vector2))
        {
            var a = (Vector2)(object)From;
            var b = (Vector2)(object)To;
            return (T)(object)new Vector2(Mix(a.X, b.X, t), Mix(a.Y, b.Y, t));
        }
        if (typeof(T) == typeof(Vector3))
        {
            var a = (Vector3)(object)From;
            var b = (Vector3)(object)To;
            return (T)(object)new Vector3(Mix(a.X, b.X, t), Mix(a.Y, b.Y, t), Mix(a.Z, b.Z, t));
        }

        var start = (Rgba)(object)From;
        var end = (Rgba)(object)To;
        return (T)(object)new Rgba(Channel(start.R, end.R, t), Channel(start.G, end.G, t),
            Channel(start.B, end.B, t), Channel(start.A, end.A, t));
    }
}

internal static class Easing
{
    public static double Sample(Ease curve, double t)
    {
        double u = 1 - t;
        return curve switch
        {
            Ease.Linear => t,
            Ease.QuadIn => t * t,
            Ease.QuadOut => 1 - u * u,
            Ease.QuadInOut => t < .5 ? 2 * t * t : 1 - 2 * u * u,
            Ease.CubicIn => t * t * t,
            Ease.CubicOut => 1 - u * u * u,
            Ease.CubicInOut => t < .5 ? 4 * t * t * t : 1 - 4 * u * u * u,
            Ease.BackOut => 1 - u * u * (2.5 * u - 1.5),
            Ease.BounceOut => Bounce(t * 2.75),
            _ => throw new ArgumentOutOfRangeException(nameof(curve))
        };
    }

    private static double Bounce(double x)
    {
        if (x < 1) return x * x;
        if (x < 2) return (x - 1.5) * (x - 1.5) + .75;
        if (x < 2.5) return (x - 2.25) * (x - 2.25) + .9375;
        return (x - 2.625) * (x - 2.625) + .984375;
    }
}
