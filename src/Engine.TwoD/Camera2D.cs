using System.Numerics;

namespace Engine.TwoD;

/// <summary>World units map to logical pixels. Angles are in radians and Y points down.</summary>
public sealed class Camera2D
{
    public Camera2D(Vector2 viewport)
    {
        if (!float.IsFinite(viewport.X) || !float.IsFinite(viewport.Y) || viewport.X <= 0 || viewport.Y <= 0)
            throw new ArgumentOutOfRangeException(nameof(viewport), "Viewport dimensions must be finite and greater than zero.");
        Viewport = viewport;
        Center = viewport / 2;
    }

    public Vector2 Viewport { get; }
    public Vector2 Center { get; set; }
    public float Rotation { get; set; }
    public float Zoom
    {
        get;
        set => field = float.IsFinite(value) && value > 0 ? value :
            throw new ArgumentOutOfRangeException("zoom", "Zoom must be finite and greater than zero.");
    } = 1;

    public Matrix3x2 Transform => LayerTransform(1);

    /// <summary>Use 1 for world sprites, smaller factors for distant layers. Shake is in screen pixels.</summary>
    public Matrix3x2 LayerTransform(float parallax, Vector2 shake = default) =>
        Matrix3x2.CreateTranslation(-Center * parallax)
        * Matrix3x2.CreateRotation(-Rotation) * Matrix3x2.CreateScale(Zoom)
        * Matrix3x2.CreateTranslation(Viewport * 0.5f + shake);

    public void FollowSmooth(Vector2 target, Rect2D limits, float seconds, float halfLife)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        if (!float.IsFinite(halfLife) || halfLife < 0) throw new ArgumentOutOfRangeException(nameof(halfLife));
        var start = Center;
        Follow(target, limits);
        if (halfLife > 0) Follow(Vector2.Lerp(Center, start, MathF.Pow(.5f, seconds / halfLife)), limits);
    }

    public Vector2 Project(Vector2 world) => Vector2.Transform(world, Transform);
    public Vector2 Unproject(Vector2 pixel) =>
        Vector2.Transform((pixel - Viewport * 0.5f) / Zoom, Matrix3x2.CreateRotation(Rotation)) + Center;

    public void Follow(Vector2 target, Rect2D limits)
    {
        static float Limit(float p, float min, float max, float extent) =>
            2 * extent >= max - min ? (min + max) / 2 : Math.Clamp(p, min + extent, max - extent);

        var (sin, cos) = MathF.SinCos(Rotation);
        var extent = (Viewport * MathF.Abs(cos) + new Vector2(Viewport.Y, Viewport.X) * MathF.Abs(sin)) / (2 * Zoom);
        Center = new(Limit(target.X, limits.X, limits.Right, extent.X),
            Limit(target.Y, limits.Y, limits.Bottom, extent.Y));
    }
}

public sealed class SpriteClip
{
    private readonly int _first, _count, _ticks;
    private readonly bool _loop;

    public SpriteClip(int first, int count, int ticksPerFrame, bool loop = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticksPerFrame);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(first, int.MaxValue - (count - 1));
        (_first, _count, _ticks, _loop) = (first, count, ticksPerFrame, loop);
    }

    public int Frame(long elapsedTicks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elapsedTicks);
        long index = elapsedTicks / _ticks;
        return _first + (int)(_loop ? index % _count : Math.Min(index, _count - 1));
    }
}
