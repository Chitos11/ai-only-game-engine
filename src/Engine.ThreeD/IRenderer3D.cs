using System.Numerics;

namespace Engine.ThreeD;

/// <summary>Opaque mesh rendering to top-down ARGB pixels. Read Pixels once after drawing a frame.</summary>
public interface IRenderer3D
{
    int Width { get; }
    int Height { get; }
    bool CullBackFaces { get; set; }
    void Begin(Camera3D camera, int skyTop, int skyBottom);
    void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true);
    ReadOnlySpan<int> Pixels { get; }
}
