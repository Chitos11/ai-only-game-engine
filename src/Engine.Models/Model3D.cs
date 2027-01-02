using System.Collections.Immutable;
using System.Numerics;
using Engine.ThreeD;

namespace Engine.Models;

public sealed record ModelNode(int Index, string? Name, int? Parent, Matrix4x4 World, int? Mesh);
public sealed record ModelImage(string? Name, string MimeType, int Bytes);
public sealed record ModelMaterial(string? Name, Vector4 BaseColor, float Metallic, float Roughness, Vector3 Emissive,
    string AlphaMode, float AlphaCutoff, bool DoubleSided, int? BaseColorImage, int? MetallicRoughnessImage,
    int? NormalImage, int? OcclusionImage, int? EmissiveImage);

public sealed class ModelPrimitive
{
    public int Mesh { get; }
    public int Index { get; }
    public int? Material { get; }
    public Mesh3D Geometry { get; }
    public ImmutableArray<Vector3> Normals { get; }
    public ImmutableArray<Vector2> UV0 { get; }
    private readonly Lazy<Mesh3D> reversed;

    internal ModelPrimitive(int mesh, int index, int? material, Mesh3D geometry,
        ImmutableArray<Vector3> normals, ImmutableArray<Vector2> uv0)
    {
        (Mesh, Index, Material, Geometry, Normals, UV0) = (mesh, index, material, geometry, normals, uv0);
        reversed = new(() =>
        {
            int[] indices = geometry.TriangleIndices.ToArray();
            for (int i = 0; i < indices.Length; i += 3)
                (indices[i], indices[i + 1]) = (indices[i + 1], indices[i]);
            return new Mesh3D(geometry.Positions.ToArray(), indices);
        });
    }

    internal Mesh3D Oriented(bool mirror) => mirror ? reversed.Value : Geometry;
}

/// <summary>Static default scene. Source indices are retained even when another scene owns a node.</summary>
public sealed class Model3D
{
    public ImmutableArray<ModelNode> Nodes { get; }
    public ImmutableArray<ModelPrimitive> Primitives { get; }
    public ImmutableArray<ModelMaterial> Materials { get; }
    public ImmutableArray<ModelImage> Images { get; }
    public ImmutableArray<string> Notes { get; }
    public int TriangleCount { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    internal readonly (ModelNode Node, ModelPrimitive[] Parts)[] Instances;

    internal Model3D(ImmutableArray<ModelNode> nodes, ImmutableArray<ModelPrimitive> primitives,
        ImmutableArray<ModelMaterial> materials, ImmutableArray<ModelImage> images, ImmutableArray<string> notes)
    {
        (Nodes, Primitives, Materials, Images, Notes) = (nodes, primitives, materials, images, notes);
        var meshes = primitives.GroupBy(p => p.Mesh).ToDictionary(group => group.Key, group => group.ToArray());
        Instances = nodes.Where(n => n.Mesh.HasValue).Select(n => (n, meshes[n.Mesh!.Value])).ToArray();
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var (node, parts) in Instances)
        foreach (var part in parts)
        {
            TriangleCount += part.Geometry.TriangleCount;
            foreach (int index in part.Geometry.TriangleIndices)
            {
                var point = Vector3.Transform(part.Geometry.Positions[index], node.World);
                if (!float.IsFinite(point.LengthSquared()))
                    throw new InvalidDataException($"Node[{node.Index}] has a non-finite transformed position.");
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }
        if (TriangleCount == 0) throw new InvalidDataException("Scene has no drawable triangles.");
        (Min, Max) = (min, max);
    }
}

public static class ModelRendering
{
    /// <summary>Draw opaque base colours. Reuse the same mesh for every instance of a given winding.</summary>
    public static void DrawModel(this IRenderer3D renderer, Model3D model, Matrix4x4 world, bool lit = false)
    {
        bool cull = renderer.CullBackFaces;
        try
        {
            foreach (var (node, parts) in model.Instances)
            {
                var transform = node.World * world;
                bool mirror = transform.GetDeterminant() < 0;
                foreach (var part in parts)
                {
                    var material = part.Material is int index ? model.Materials[index] : null;
                    renderer.CullBackFaces = cull && material?.DoubleSided != true;
                    var color = material?.BaseColor ?? Vector4.One;
                    int rgb = Srgb(color.X) << 16 | Srgb(color.Y) << 8 | Srgb(color.Z);
                    renderer.Draw(part.Oriented(mirror), transform, rgb, lit);
                }
            }
        }
        finally { renderer.CullBackFaces = cull; }
    }

    private static int Srgb(float x) => (int)MathF.Round(255 * (x <= .0031308f
        ? 12.92f * x : 1.055f * MathF.Pow(x, 1 / 2.4f) - .055f));
}
