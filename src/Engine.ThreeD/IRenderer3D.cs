using System.Numerics;

namespace Engine.ThreeD;

/// <summary>Opaque mesh rendering to top-down ARGB pixels. Read Pixels once after drawing a frame.</summary>
public interface IRenderer3D
{
    int Width { get; }
    int Height { get; }
    bool CullBackFaces { get; set; }
    // Optional surface parameters. Fixed-function renderers keep their original shading.
    float TimeSeconds { get => 0; set { } }
    float FogDensity { get => 0; set { } }
    float Ambient { get => .62f; set { } }
    /// <summary>Direction towards the sun. Set a finite nonzero vector before Begin.</summary>
    Vector3 SunDirection { get => SunLight.Default; set { } }
    /// <summary>SDL shadows in world units from the camera. Zero disables the shadow pass.</summary>
    float ShadowDistance { get => 0; set { } }
    Vector4 Material { get => default; set { } }
    /// <summary>Label draws for frame3d. Omitted labels inherit the enclosing group.</summary>
    IDisposable Group(string? entity = null, string? name = null) => EmptyGroup.Instance;
    private sealed class EmptyGroup : IDisposable
    {
        internal static readonly EmptyGroup Instance = new();
        public void Dispose() { }
    }

    void Begin(Camera3D camera, int skyTop, int skyBottom);
    void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true);
    // CPU and legacy renderers retain indexed base colour drawing.
    void DrawSurface(SurfaceGeometry geometry, Matrix4x4 model, PbrMaterial material, bool lit) =>
        Draw(geometry.Oriented(model.GetDeterminant() < 0), model, material.FallbackColor, lit);
    ReadOnlySpan<int> Pixels { get; }
}

internal static class SunLight
{
    internal static readonly Vector3 Default = new(-.6f, 1, .32f);

    internal static Vector3 Normalize(Vector3 direction, float distance)
    {
        if (!float.IsFinite(distance) || distance < 0)
            throw new ArgumentOutOfRangeException(nameof(IRenderer3D.ShadowDistance), "Use a finite nonnegative shadow distance.");
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || !float.IsFinite(direction.Z)
            || direction == Vector3.Zero)
            throw new ArgumentException("Use a finite nonzero light direction.", nameof(IRenderer3D.SunDirection));
        // Scale extreme finite vectors before squaring to avoid underflow and overflow.
        if (!float.IsNormal(direction.LengthSquared()))
            direction /= MathF.Max(MathF.Abs(direction.X), MathF.Max(MathF.Abs(direction.Y), MathF.Abs(direction.Z)));
        return Vector3.Normalize(direction);
    }
}
