using System.Numerics;
using System.Text.Json.Serialization;

namespace Engine.ThreeD;

public readonly record struct Box3D
{
    [JsonConstructor]
    public Box3D(Vector3 center, Vector3 size)
    {
        if (!float.IsFinite(center.LengthSquared()))
            throw new ArgumentOutOfRangeException(nameof(center), "The squared length of the center must be finite.");
        if (!float.IsFinite(size.LengthSquared()) || size.X <= 0 || size.Y <= 0 || size.Z <= 0)
            throw new ArgumentOutOfRangeException(nameof(size),
                "All dimensions must be greater than zero and their sum of squares must be finite.");
        Center = center;
        Size = size;
    }

    public Vector3 Center { get; }
    public Vector3 Size { get; }
    public Vector3 Min => Center - Size * 0.5f;
    public Vector3 Max => Center + Size * 0.5f;

    public bool Overlaps(Box3D other)
    {
        var d = Vector3.Abs(Center - other.Center) - (Size + other.Size) * 0.5f;
        return d.X < 0 && d.Y < 0 && d.Z < 0;
    }

    public bool TouchesSphere(Vector3 point, float radius)
    {
        if (radius < 0 || !float.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));
        return Vector3.DistanceSquared(point, Vector3.Clamp(point, Min, Max)) <= radius * radius;
    }
}

[Flags]
public enum Contact3D { None = 0, Left = 1, Right = 2, Down = 4, Up = 8, Back = 16, Front = 32 }

/// <summary>Axis-aligned box. Sweeps X, Y, Z against static boxes in that order.</summary>
public sealed class BoxBody3D
{
    public BoxBody3D(Vector3 center, Vector3 size)
    {
        var box = new Box3D(center, size);
        Center = box.Center;
        Size = box.Size;
    }

    public Vector3 Center { get; set; }
    public Vector3 Size { get; }
    public Vector3 Velocity { get; set; }
    public Box3D Bounds => new(Center, Size);

    public Contact3D Move(ReadOnlySpan<Box3D> solids, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        var p = Center;
        var v = Velocity;
        if (!float.IsFinite((p + v * seconds).LengthSquared())) throw new InvalidOperationException("Invalid movement.");
        var contacts = Contact3D.None;
        for (int axis = 0; axis < 3; axis++)
        {
            float delta = v[axis] * seconds;
            if (delta == 0) continue;
            float end = p[axis] + delta;
            int b = (axis + 1) % 3, c = (axis + 2) % 3;
            foreach (var wall in solids)
            {
                var gap = Vector3.Abs(p - wall.Center) - (Size + wall.Size) * 0.5f;
                if (gap[b] >= 0 || gap[c] >= 0) continue;
                float boundary = wall.Center[axis] - MathF.CopySign((wall.Size[axis] + Size[axis]) * 0.5f, delta);
                bool blocked = delta > 0 ? p[axis] <= boundary && end >= boundary
                                         : p[axis] >= boundary && end <= boundary;
                if (!blocked) continue;
                end = boundary;
                v[axis] = 0;
                contacts |= (Contact3D)((delta > 0 ? 2 : 1) << (2 * axis));
            }
            p[axis] = end;
        }
        Center = p;
        Velocity = v;
        return contacts;
    }
}
