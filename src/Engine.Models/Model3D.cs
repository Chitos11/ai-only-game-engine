using System.Collections.Immutable;
using System.Numerics;
using Engine.ThreeD;

namespace Engine.Models;

public sealed record ModelNode(int Index, string? Name, int? Parent, Matrix4x4 World, int? Mesh);
public sealed record ModelImage(string? Name, string MimeType, int Bytes);
public sealed record ModelMaterial(string? Name, Vector4 BaseColor, float Metallic, float Roughness, Vector3 Emissive,
    string AlphaMode, float AlphaCutoff, bool DoubleSided, int? BaseColorImage, int? MetallicRoughnessImage,
    int? NormalImage, int? OcclusionImage, int? EmissiveImage)
{
    internal PbrMaterial Surface { get; init; } = PbrMaterial.Default;
}

public sealed class ModelPrimitive
{
    public int Mesh { get; }
    public int Index { get; }
    public int? Material { get; }
    public Mesh3D Geometry => Surface.Mesh;
    public ImmutableArray<Vector3> Normals => Surface.Normals;
    public ImmutableArray<Vector2> UV0 => Surface.UV0;
    public ImmutableArray<Vector4> Tangents => Surface.Tangents;
    public ImmutableArray<Vector4> Colors => Surface.Colors;
    internal SurfaceGeometry Surface { get; }

    internal ModelPrimitive(int mesh, int index, int? material, SurfaceGeometry surface) =>
        (Mesh, Index, Material, Surface) = (mesh, index, material, surface);
}

/// <summary>Static default scene. Source indices are retained even when another scene owns a node.</summary>
public sealed class Model3D
{
    public string Name { get; }
    public ImmutableArray<ModelNode> Nodes { get; }
    public ImmutableArray<ModelPrimitive> Primitives { get; }
    public ImmutableArray<ModelMaterial> Materials { get; }
    public ImmutableArray<ModelImage> Images { get; }
    public ImmutableArray<string> Notes { get; }
    public int TriangleCount { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }
    internal readonly (ModelNode Node, ModelPrimitive[] Parts)[] Instances;

    internal Model3D(string name, ImmutableArray<ModelNode> nodes, ImmutableArray<ModelPrimitive> primitives,
        ImmutableArray<ModelMaterial> materials, ImmutableArray<ModelImage> images, ImmutableArray<string> notes)
    {
        Name = name;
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
    /// <summary>Render a static scene with optional sunlight and its registered materials.</summary>
    public static void DrawModel(this IRenderer3D renderer, Model3D model, Matrix4x4 world, bool lit = true)
    {
        if (renderer is SceneRecorder recorder)
            recorder.DrawModel(model, world, lit);
        else
            DrawParts(renderer, model, world, lit);
    }

    internal static void DrawParts(IRenderer3D renderer, Model3D model, Matrix4x4 world, bool lit)
    {
        bool cull = renderer.CullBackFaces;
        try
        {
            foreach (var (node, parts) in model.Instances)
            {
                var transform = node.World * world;
                foreach (var part in parts)
                {
                    var material = part.Material is int index ? model.Materials[index] : null;
                    renderer.CullBackFaces = cull && material?.DoubleSided != true;
                    renderer.DrawSurface(part.Surface, transform, material?.Surface ?? PbrMaterial.Default, lit);
                }
            }
        }
        finally { renderer.CullBackFaces = cull; }
    }
}
