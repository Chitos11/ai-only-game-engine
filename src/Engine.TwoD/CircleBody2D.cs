using System.Numerics;
using Engine.Core;

namespace Engine.TwoD;

public enum EdgeMode { Clamp, Bounce }

/// <summary>A moving circle in world units. Velocity is measured in units per second.</summary>
public sealed class CircleBody2D
{
    public CircleBody2D(Vector2 position, float radius, EdgeMode edges = EdgeMode.Clamp)
    {
        if (!float.IsFinite(radius) || radius <= 0)
            throw new ArgumentOutOfRangeException(nameof(radius), "Radius must be finite and greater than zero.");
        Position = position;
        Radius = radius;
        Edges = edges;
    }

    public Vector2 Position { get; set; }
    public Vector2 Velocity { get; set; }
    public float Radius { get; }
    public EdgeMode Edges { get; }

    public bool Touches(CircleBody2D other)
    {
        float range = Radius + other.Radius;
        return Vector2.DistanceSquared(Position, other.Position) <= range * range;
    }
}

/// <summary>Rectangular play area with an origin at (0, 0).</summary>
public sealed class Bounds2D
{
    public Bounds2D(float width, float height)
    {
        if (!float.IsFinite(width) || width <= 0)
            throw new ArgumentOutOfRangeException(nameof(width));
        if (!float.IsFinite(height) || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(height));
        Size = new Vector2(width, height);
    }

    public Vector2 Size { get; }

    public bool Contains(CircleBody2D body)
    {
        var p = body.Position;
        float r = body.Radius;
        return p.X >= r && p.Y >= r && p.X <= Size.X - r && p.Y <= Size.Y - r;
    }

    public void Move(World world, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));

        foreach (var body in world.Read<CircleBody2D>())
        {
            Vector2 p = body.Position + body.Velocity * seconds;
            Vector2 v = body.Velocity;
            (p.X, v.X) = Resolve(p.X, v.X, body.Radius, Size.X - body.Radius, body.Edges);
            (p.Y, v.Y) = Resolve(p.Y, v.Y, body.Radius, Size.Y - body.Radius, body.Edges);
            body.Position = p;
            body.Velocity = v;
        }
    }

    private static (float, float) Resolve(float p, float v, float min, float max, EdgeMode edges)
    {
        if (min > max || !float.IsFinite(p) || !float.IsFinite(v))
            throw new InvalidOperationException("Invalid body state or body too large for the play area.");
        if (min == max) return (min, 0);
        if (p > min && p < max) return (p, v);
        if (edges == EdgeMode.Clamp)
            return (Math.Clamp(p, min, max), p <= min ? Math.Max(0, v) : Math.Min(0, v));

        // Fold the distance into a round trip, preserving overshoot across multiple bounces.
        float length = max - min;
        float offset = (p - min) % (2 * length);
        if (offset < 0) offset += 2 * length;
        if (offset == 0) return (min, MathF.Abs(v));
        if (offset == length) return (max, -MathF.Abs(v));
        return offset < length ? (min + offset, v) : (max - (offset - length), -v);
    }
}
