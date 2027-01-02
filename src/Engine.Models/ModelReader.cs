using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.ThreeD;
using SharpGLTF.Schema2;
using SharpGLTF.Validation;

namespace Engine.Models;

/// <summary>Preflight the container and resource budgets before asking SharpGLTF to validate and decode.</summary>
internal sealed class ModelReader(string modelName)
{
    private const int ByteLimit = 64 * 1024 * 1024;
    private readonly Dictionary<string, byte[]> content = new(StringComparer.Ordinal);
    private readonly HashSet<string> notes = new(StringComparer.Ordinal);
    private long bytes;

    public IEnumerable<string> Paths => content.Keys;

    private static void Check(string item, long value, long limit)
    {
        if (value > limit) throw new InvalidDataException($"{item}: {value} exceeds the limit of {limit}.");
    }

    private byte[] ReadFile(string directory, string file, string element)
    {
        try
        {
            string full = AssetPath.Resolve(directory, file, "Model", "glTF");
            if (content.TryGetValue(full, out var cached)) return cached;
            using var stream = File.OpenRead(full);
            long length = stream.Length;
            bytes += length;
            Check("Model bytes including dependencies", bytes, ByteLimit);
            byte[] result = new byte[length];
            stream.ReadExactly(result);
            return content[full] = result;
        }
        catch (InvalidDataException e) { throw new InvalidDataException($"{element} '{file}': {e.Message}"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidDataException($"{element} '{file}': missing or unreadable file.");
        }
    }

    public Model3D Read(string directory, string file)
    {
        string ext = Path.GetExtension(file).ToLowerInvariant();
        if (ext is not (".glb" or ".gltf")) throw new InvalidDataException("Expected a .glb or .gltf file.");
        byte[] data = ReadFile(directory, file, "Model");
        using var json = JsonDocument.Parse(ext == ".glb" ? GlbJson(data) : data);
        var root = json.RootElement;
        var required = Items(root, "extensionsRequired").Select(name => name.GetString()).ToArray();
        if (required.Length != 0)
            throw new InvalidDataException($"Required extensions: {string.Join(", ", required)}. Disable them and export again.");
        foreach (var name in Items(root, "extensionsUsed"))
            notes.Add($"Optional extension '{name}' may look different.");
        CheckScene(root);

        // Resolve exactly the declared resources. The parser never receives a directory or network resolver.
        var resources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string folder = Path.GetDirectoryName(content.Keys.Single())!;
        foreach (var (key, kind) in new[] { ("buffers", "Buffer"), ("images", "Image") })
        {
            int index = -1;
            foreach (var item in Items(root, key))
            {
                index++;
                if (!item.TryGetProperty("uri", out var uri)) continue;
                string raw = uri.GetString() ?? "";
                if (raw.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                string relative = Uri.UnescapeDataString(raw);
                resources[raw] = ReadFile(folder, relative, $"{kind}[{index}]");
            }
        }

        var reader = ReadContext.Create(uri => resources.TryGetValue(uri, out var bytes)
            ? bytes : throw new InvalidDataException("Undeclared glTF resource."));
        reader.Validation = ValidationMode.Strict;
        reader.ImageDecoder = ModelImages.CheckFormat;
        using var input = new MemoryStream(data, writable: false);
        return ConvertScene(ext == ".glb" ? reader.ReadBinarySchema2(input) : reader.ReadTextSchema2(input), root);
    }

    private static ReadOnlyMemory<byte> GlbJson(byte[] data)
    {
        if (data.Length < 20 || !data.AsSpan(0, 4).SequenceEqual("glTF"u8) || UInt(4) != 2 ||
            UInt(8) != data.Length || !data.AsSpan(16, 4).SequenceEqual("JSON"u8))
            throw new InvalidDataException("Invalid or truncated GLB header.");
        for (int offset = 12; offset < data.Length;)
        {
            if (offset + 8 > data.Length || UInt(offset) % 4 != 0 || UInt(offset) > data.Length - offset - 8)
                throw new InvalidDataException("Invalid or truncated GLB chunk.");
            offset += (int)UInt(offset) + 8;
        }
        return data.AsMemory(20, (int)UInt(12));

        uint UInt(int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static IEnumerable<JsonElement> Items(JsonElement parent, string property) =>
        parent.TryGetProperty(property, out var list) ? list.EnumerateArray() : [];

    // Visit parents first without recursion. Check disconnected trees too, before the library walks them.
    private static void CheckHierarchy(JsonElement[] nodes)
    {
        int count = nodes.Length;
        var parent = new int?[count];
        for (int i = 0; i < count; i++)
        foreach (var child in Items(nodes[i], "children"))
        {
            int n = child.GetInt32();
            if ((uint)n >= count || parent[n] != null)
                throw new InvalidDataException($"Node[{i}] has an invalid or repeated child Node[{n}].");
            parent[n] = i;
        }
        int[] depths = new int[count];
        Stack<int> chain = new();
        for (int i = 0; i < count; i++)
        {
            int depth = 0;
            for (int? n = i; n.HasValue; n = parent[n.Value])
            {
                depth = depths[n.Value];
                if (depth == -1) throw new InvalidDataException($"Node[{n}] cycle in hierarchy.");
                if (depth != 0) break;
                depths[n.Value] = -1;
                chain.Push(n.Value);
            }
            while (chain.TryPop(out int index)) depths[index] = ++depth;
        }
        Check("Node depth", depths.DefaultIfEmpty().Max(), 256);
    }

    private void CheckScene(JsonElement root)
    {
        int count = root.TryGetProperty("nodes", out var list) ? list.GetArrayLength() : 0;
        Check("Nodes", count, 10_000);
        var nodes = Items(root, "nodes").ToArray();
        CheckHierarchy(nodes);
        var scenes = Items(root, "scenes").ToArray();
        int scene = root.TryGetProperty("scene", out var selected) ? selected.GetInt32() : 0;
        if ((uint)scene >= scenes.Length) throw new InvalidDataException($"Scene[{scene}] missing. No triangles to draw.");
        var accessors = Items(root, "accessors").ToArray();
        for (int i = 0; i < accessors.Length; ++i)
            Check($"Accessor[{i}] count", accessors[i].GetProperty("count").GetInt64(), 3_000_000);
        var meshes = Items(root, "meshes").ToArray();
        long[] vertices = new long[meshes.Length];
        long[] triangles = new long[meshes.Length];
        for (int m = 0; m < meshes.Length; m++)
        {
            int p = -1;
            foreach (var part in Items(meshes[m], "primitives"))
            {
                string at = $"Mesh[{m}].Primitive[{++p}]";
                int mode = part.TryGetProperty("mode", out var value) ? value.GetInt32() : 4;
                if (mode is not (4 or 5 or 6))
                    throw new InvalidDataException($"{at}: points and lines are unsupported. Export triangles.");
                if (!part.TryGetProperty("attributes", out var attrs) || !attrs.TryGetProperty("POSITION", out var pos))
                    throw new InvalidDataException($"{at}: missing POSITION.");
                int position = pos.GetInt32();
                if ((uint)position >= accessors.Length) throw new InvalidDataException($"{at}: missing Accessor[{position}].");
                vertices[m] += accessors[position].GetProperty("count").GetInt32();
                int a = part.TryGetProperty("indices", out var indices) ? indices.GetInt32() : pos.GetInt32();
                if ((uint)a >= accessors.Length) throw new InvalidDataException($"{at}: missing Accessor[{a}].");
                if (!accessors[a].TryGetProperty("count", out var length) || !length.TryGetInt32(out var size))
                    throw new InvalidDataException($"{at}: invalid Accessor[{a}] count.");
                if (size < 3 || mode == 4 && size % 3 != 0)
                    throw new InvalidDataException($"{at}: Accessor[{a}] has an invalid triangle count ({size} entries).");
                triangles[m] += mode == 4 ? size / 3 : size - 2;
                if (part.TryGetProperty("targets", out _)) notes.Add("Morph targets are ignored. Showing the base pose.");
            }
        }

        long total = 0, loadedVertices = 0;
        HashSet<int> used = [];
        Stack<int> chain = new();
        HashSet<int> visited = [];
        foreach (var node in Items(scenes[scene], "nodes")) chain.Push(node.GetInt32());
        while (chain.TryPop(out int n))
        {
            if ((uint)n >= count || !visited.Add(n)) throw new InvalidDataException($"Invalid or repeated Node[{n}].");
            if (nodes[n].TryGetProperty("mesh", out var mesh))
            {
                int m = mesh.GetInt32();
                if ((uint)m >= meshes.Length) throw new InvalidDataException($"Node[{n}] refers to missing Mesh[{m}].");
                total += triangles[m];
                if (used.Add(m)) loadedVertices += vertices[m];
            }
            foreach (var child in Items(nodes[n], "children")) chain.Push(child.GetInt32());
        }
        Check("Scene triangles", total, 1_000_000);
        Check("Primitive vertices", loadedVertices, 3_000_000);
        if (total == 0) throw new InvalidDataException($"Scene[{scene}] has no drawable triangles.");
    }


    private Model3D ConvertScene(ModelRoot root, JsonElement source)
    {
        if (root.LogicalSkins.Count != 0) notes.Add("Skins are ignored. Showing the base pose.");
        if (root.LogicalAnimations.Count != 0) notes.Add("Animations are ignored. Showing the base pose.");
        if (root.LogicalCameras.Count != 0) notes.Add("Cameras are ignored.");
        if (root.LogicalPunctualLights.Count != 0) notes.Add("Lights are ignored.");
        var pixels = ModelImages.Decode(root.LogicalImages, Items(source, "images").ToArray());

        var nodes = new List<ModelNode>();
        var parts = new List<ModelPrimitive>();
        HashSet<int> loaded = [];
        foreach (var node in (root.DefaultScene ?? root.LogicalScenes[0]).VisualChildren)
            Visit(node, null, Matrix4x4.Identity);
        var materials = root.LogicalMaterials.Select(m => MaterialInfo(m, source.GetProperty("materials")[m.LogicalIndex], pixels)).ToArray();
        var images = root.LogicalImages.Select(i => new ModelImage(i.Name, i.Content.MimeType, i.Content.Content.Length));
        return new(modelName, [.. nodes.OrderBy(n => n.Index)], [.. parts.OrderBy(p => p.Mesh)], [.. materials], [.. images], [.. notes]);

        void Visit(Node node, int? parent, Matrix4x4 world)
        {
            world = node.LocalMatrix * world;
            nodes.Add(new(node.LogicalIndex, node.Name, parent, world, node.Mesh?.LogicalIndex));
            if (node.Mesh is { } mesh && loaded.Add(mesh.LogicalIndex))
            {
                foreach (var part in mesh.Primitives)
                {
                    var positions = part.GetVertexAccessor("POSITION").AsVector3Array().ToArray();
                    var indices = new List<int>();
                    foreach (var (a, b, c) in part.GetTriangleIndices())
                    {
                        indices.Add(a);
                        indices.Add(b);
                        indices.Add(c);
                    }
                    var normal = part.GetVertexAccessor("NORMAL");
                    var uv = part.GetVertexAccessor("TEXCOORD_0");
                    if (uv == null && part.Material is { } material && material.Channels.Any(c => c.Texture != null))
                        notes.Add($"Mesh[{mesh.LogicalIndex}].Primitive[{part.LogicalIndex}] uses a texture without UV0. Sampling at (0,0).");
                    var tangent = part.GetVertexAccessor("TANGENT");
                    var color = part.GetVertexAccessor("COLOR_0");
                    if (indices.Count == 0)
                        throw new InvalidDataException($"Mesh[{mesh.LogicalIndex}].Primitive[{part.LogicalIndex}] has no triangles.");
                    parts.Add(new(mesh.LogicalIndex, part.LogicalIndex, part.Material?.LogicalIndex,
                        new SurfaceGeometry(new Mesh3D(positions, indices.ToArray()),
                            normal == null ? [] : [.. normal.AsVector3Array()], uv == null ? [] : [.. uv.AsVector2Array()],
                            tangent == null ? [] : [.. tangent.AsVector4Array()], color == null ? [] : [.. color.AsColorArray(1)])));
                }
            }
            foreach (var child in node.VisualChildren) Visit(child, node.LogicalIndex, world);
        }
    }

    private ModelMaterial MaterialInfo(Material material, JsonElement source, SurfaceImage[] pixels)
    {
        var pbr = material.FindChannel("MetallicRoughness");
        var emissive = material.FindChannel("Emissive")?.Color ?? Vector4.Zero;
        if (material.Alpha == AlphaMode.BLEND) notes.Add($"{material.Alpha} materials are drawn opaque.");
        var info = new ModelMaterial(material.Name, material.FindChannel("BaseColor")?.Color ?? Vector4.One,
            pbr?.GetFactor("MetallicFactor") ?? 1, pbr?.GetFactor("RoughnessFactor") ?? 1,
            new(emissive.X, emissive.Y, emissive.Z), material.Alpha.ToString(), material.AlphaCutoff, material.DoubleSided,
            Image("BaseColor"), Image("MetallicRoughness"), Image("Normal"), Image("Occlusion"), Image("Emissive"));

        return info with
        {
            Surface = new(info.BaseColor, info.Metallic, info.Roughness, info.Emissive,
                material.Alpha == AlphaMode.MASK ? info.AlphaCutoff : -1, info.DoubleSided,
                Factor("normalTexture", "scale"), Factor("occlusionTexture", "strength"),
                Map("BaseColor"), Map("MetallicRoughness"), Map("Normal"), Map("Occlusion"), Map("Emissive"))
        };

        int? Image(string channel) => material.FindChannel(channel)?.Texture?.PrimaryImage?.LogicalIndex;
        float Factor(string key, string property) =>
            source.TryGetProperty(key, out var map) && map.TryGetProperty(property, out var x) ? x.GetSingle() : 1;

        SurfaceMap? Map(string channel)
        {
            if (Image(channel) is not int index) return null;
            var slot = material.FindChannel(channel)!.Value;
            if (slot.TextureCoordinate != 0)
            {
                notes.Add($"Material[{material.LogicalIndex}] {channel} texture uses TEXCOORD_{slot.TextureCoordinate}. Only UV0 is supported.");
                return null;
            }
            var s = slot.TextureSampler;
            if (s == null) return new(pixels[index], default);
            // glTF sampler constants. Omitted filters default to linear with trilinear minification.
            int min = (int)s.MinFilter;
            return new(pixels[index], new(Wrap(s.WrapS), Wrap(s.WrapT), min is 9728 or 9984 or 9986,
                (int)s.MagFilter == 9728, min is 9728 or 9729, min is 9984 or 9985));
        }

        static Wrap3D Wrap(TextureWrapMode mode) => (int)mode switch
        {
            33071 => Wrap3D.Clamp, 33648 => Wrap3D.MirroredRepeat, _ => Wrap3D.Repeat
        };
    }
}
