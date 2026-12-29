using System.Numerics;

namespace Engine.ThreeD;

/// <summary>Right-handed coordinates. The perspective field of view is vertical, in radians.</summary>
public sealed class Camera3D
{
    private readonly Matrix4x4 _view;
    public Vector3 Position { get; }
    public float FieldOfView { get; }
    public float Near { get; }
    public float Far { get; }

    public Camera3D(Vector3 position, Vector3 target, Vector3 up, float fieldOfView = MathF.PI / 3,
        float near = 0.1f, float far = 200f)
    {
        float normal = Vector3.Cross(target - position, up).LengthSquared();
        if (!float.IsFinite(normal) || normal < 1e-10f)
            throw new ArgumentException("Camera needs a direction and an independent up vector.");
        if (!(fieldOfView > 0 && fieldOfView < MathF.PI)) throw new ArgumentOutOfRangeException(nameof(fieldOfView));
        if (!(near > 0 && near < far && float.IsFinite(far))) throw new ArgumentOutOfRangeException(nameof(near));
        _view = Matrix4x4.CreateLookAt(position, target, up);
        (Position, FieldOfView, Near, Far) = (position, fieldOfView, near, far);
    }

    public Matrix4x4 ViewProjection(int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        return _view * Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, (float)width / height, Near, Far);
    }

    public bool TryProject(Vector3 position, int width, int height, out Vector3 pixel)
    {
        var p = Vector4.Transform(new Vector4(position, 1), ViewProjection(width, height));
        pixel = default;
        if (!(p.W > 0 && p.Z >= 0 && p.Z <= p.W && MathF.Abs(p.X) <= p.W && MathF.Abs(p.Y) <= p.W))
            return false;
        pixel = Screen(p, width, height);
        return true;
    }

    /// <summary>World ray for a point on the closed [0,width] by [0,height] viewport.</summary>
    public (Vector3 Origin, Vector3 Direction) ScreenRay(Vector2 pixel, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (!(pixel.X >= 0 && pixel.X <= width && pixel.Y >= 0 && pixel.Y <= height))
            throw new ArgumentOutOfRangeException(nameof(pixel), "Expected a point inside the viewport.");
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(FieldOfView, (float)width / height, Near, Far);
        var viewDirection = new Vector3((2 * pixel.X / width - 1) / projection.M11,
            (1 - 2 * pixel.Y / height) / projection.M22, -1);
        var direction = Vector3.TransformNormal(viewDirection, Matrix4x4.Transpose(_view));
        return (Position, Vector3.Normalize(direction));
    }

    internal static Vector3 Screen(Vector4 p, int width, int height) =>
        new((p.X / p.W + 1) * width * 0.5f, (1 - p.Y / p.W) * height * 0.5f, p.Z / p.W);
}
