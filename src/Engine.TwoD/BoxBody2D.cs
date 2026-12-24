using System.Numerics;

namespace Engine.TwoD;

public readonly record struct Rect2D(float X, float Y, float Width, float Height)
{
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Center => new(X + Width / 2, Y + Height / 2);
    public bool Contains(Vector2 p) => p.X >= X && p.Y >= Y && p.X < Right && p.Y < Bottom;
    public bool Overlaps(Rect2D b) => X < b.Right && b.X < Right && Y < b.Bottom && b.Y < Bottom;
}

[Flags]
public enum Contact2D { None = 0, Left = 1, Right = 2, Up = 4, Down = 8 }

/// <summary>Kinematic box against static rectangles. Spawn outside walls, then sweep X and Y in order.</summary>
public sealed class BoxBody2D
{
    public BoxBody2D(Vector2 center, Vector2 size)
    {
        if (!float.IsFinite(size.X) || !float.IsFinite(size.Y) || size.X <= 0 || size.Y <= 0)
            throw new ArgumentOutOfRangeException(nameof(size), "Both dimensions must be finite and greater than zero.");
        Center = center;
        Size = size;
    }

    public Vector2 Size { get; }
    public Vector2 Center { get; set; }
    public Vector2 Velocity { get; set; }
    public Rect2D Bounds => new(Center.X - Size.X / 2, Center.Y - Size.Y / 2, Size.X, Size.Y);

    public Contact2D Move(ReadOnlySpan<Rect2D> solids, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        Vector2 step = Velocity * seconds;
        if (!float.IsFinite(step.X + Center.X) || !float.IsFinite(step.Y + Center.Y))
            throw new InvalidOperationException("Invalid box position or velocity.");
        bool x = Sweep(solids, true, step.X);
        bool y = Sweep(solids, false, step.Y);
        Velocity = new(x ? 0 : Velocity.X, y ? 0 : Velocity.Y);
        return (x ? step.X > 0 ? Contact2D.Right : Contact2D.Left : 0)
             | (y ? step.Y > 0 ? Contact2D.Down : Contact2D.Up : 0);
    }

    private bool Sweep(ReadOnlySpan<Rect2D> solids, bool horizontal, float delta)
    {
        if (delta == 0) return false;
        var b = Bounds;
        float start = horizontal ? Center.X : Center.Y;
        float half = (horizontal ? Size.X : Size.Y) / 2;
        float end = start + delta;
        bool blocked = false;
        foreach (var wall in solids)
        {
            bool separated = horizontal ? b.Y >= wall.Bottom || b.Bottom <= wall.Y
                                        : b.X >= wall.Right || b.Right <= wall.X;
            if (separated) continue;
            float near = (horizontal ? wall.X : wall.Y) - half;
            float far = (horizontal ? wall.Right : wall.Bottom) + half;
            if (delta > 0 && start <= near && end >= near) { end = near; blocked = true; }
            if (delta < 0 && start >= far && end <= far) { end = far; blocked = true; }
        }
        Center = horizontal ? new(end, Center.Y) : new(Center.X, end);
        return blocked;
    }
}
