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
