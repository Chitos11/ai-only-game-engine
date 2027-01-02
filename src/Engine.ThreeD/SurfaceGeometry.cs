using System.Collections.Immutable;
using System.Numerics;

namespace Engine.ThreeD;

/// <summary>One decoded, top-down RGBA8 image. The material slot determines its colour space.</summary>
public sealed class SurfaceImage(int width, int height, ReadOnlyMemory<byte> pixels)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public ReadOnlyMemory<byte> Pixels { get; } = pixels;
}

public enum Wrap3D { Repeat, MirroredRepeat, Clamp }
public readonly record struct Sampling3D(Wrap3D U, Wrap3D V, bool PointMin, bool PointMag, bool NoMips, bool PointMip);
public sealed record SurfaceMap(SurfaceImage Image, Sampling3D Sampling);

/// <summary>Metallic-roughness factors are linear. Negative cutoff denotes an opaque surface.</summary>
public sealed record PbrMaterial(
    Vector4 Color, float Metallic, float Roughness, Vector3 Emissive, float Cutoff, bool DoubleSided,
    float NormalScale, float OcclusionStrength, SurfaceMap? Albedo, SurfaceMap? MetalRough,
    SurfaceMap? Normal, SurfaceMap? Occlusion, SurfaceMap? Emission)
{
    public static readonly PbrMaterial Default = new(Vector4.One, 1, 1, Vector3.Zero, -1, false, 1, 1,
        null, null, null, null, null);

    internal int FallbackColor => Srgb(Color.X) << 16 | Srgb(Color.Y) << 8 | Srgb(Color.Z);

    private static int Srgb(float x) => (int)MathF.Round(255 * (x <= .0031308f
        ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f));
}

/// <summary>Immutable optional vertex channels shared by instances of a single primitive.</summary>
public sealed class SurfaceGeometry(Mesh3D mesh, ImmutableArray<Vector3> normals, ImmutableArray<Vector2> uv0,
    ImmutableArray<Vector4> tangents, ImmutableArray<Vector4> colors)
{
    public Mesh3D Mesh { get; } = mesh;
    private readonly Lazy<Mesh3D> reversed = new(() =>
    {
        int[] indices = mesh.TriangleIndices.ToArray();
        for (int i = 0; i < indices.Length; i += 3)
            (indices[i], indices[i + 1]) = (indices[i + 1], indices[i]);
        return new Mesh3D(mesh.Positions.ToArray(), indices);
    });
    private static ImmutableArray<T> Channel<T>(Mesh3D mesh, ImmutableArray<T> values, string name)
    {
        if (values.IsDefaultOrEmpty) return [];
        if (values.Length != mesh.Positions.Length)
            throw new ArgumentException("Expected one value per vertex or an empty channel.", name);
        return values;
    }

    internal Mesh3D Oriented(bool mirror) => mirror ? reversed.Value : Mesh;

    public ImmutableArray<Vector3> Normals { get; } = Channel(mesh, normals, nameof(normals));
    public ImmutableArray<Vector2> UV0 { get; } = Channel(mesh, uv0, nameof(uv0));
    public ImmutableArray<Vector4> Tangents { get; } = Channel(mesh, tangents, nameof(tangents));
    public ImmutableArray<Vector4> Colors { get; } = Channel(mesh, colors, nameof(colors));
}
