using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Engine.Gpu;
using Engine.Models;

namespace DesktopCheck;

// Build real external-buffer glTF files, then use the same public loader as games.
// Both the temporary files and the generator stay out of the timed frame loop.
internal static class SceneModels
{
    internal const int TextureSize = 1024;

    public static Model3D[] Read(bool swatches, out double elapsedMs)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string path = directory.FullName;
            if (swatches) Texture(path, 0, 1);
            else for (int i = 0; i < 5; i++) Texture(path, i, TextureSize);
            int count = swatches ? 2 : 10;
            var models = new Dictionary<string, object>();
            for (int i = 0; i < count; i++)
            {
                string name = $"model{i}";
                Write(path, name, i, swatches);
                models.Add(name, new { file = name + ".gltf" });
            }
            string manifest = Path.Combine(path, "models.json");
            File.WriteAllText(manifest, JsonSerializer.Serialize(new { format = 1, models }));
            long start = Stopwatch.GetTimestamp();
            var profile = new ModelProfile(manifest);
            var loaded = models.Keys.Select(key => profile[key]).ToArray();
            elapsedMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return loaded;
        }
        finally { directory.Delete(true); }
    }

    static void Texture(string directory, int map, int size)
    {
        byte[] pixels = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        for (int x = 0; x < size; x++)
        {
            bool light = ((x / 64 + y / 64) & 1) == 0;
            (int r, int g, int b, int a) = map switch
            {
                0 => light ? (255, 255, 255, 255) : (185, 210, 245, 64),
                1 => (0, light ? 170 : 110, 100, 255),
                2 => (light ? 148 : 108, 128, 253, 255),
                3 => (light ? 255 : 180, 0, 0, 255),
                _ => (0, light ? 100 : 0, 150, 255)
            };
            int offset = 4 * (y * size + x);
            pixels[offset] = (byte)r;
            pixels[offset+1] = (byte)g;
            pixels[offset+2] = (byte)b;
            pixels[offset+3] = (byte)a;
        }
        using var file = File.Create(Path.Combine(directory, $"map{map}.png"));
        Png.Write(file, size, size, pixels);
    }

    static void Write(string directory, string name, int id, bool swatch)
    {
        List<Vector3> positions = [], normals = [];
        List<Vector2> uv = [];
        List<ushort> indices = [];
        if (swatch)
        {
            positions.AddRange([new(-1,-1,0), new(1,-1,0), new(1,1,0), new(-1,1,0)]);
            normals.AddRange(Enumerable.Repeat(Vector3.UnitZ, 4));
            uv.AddRange([Vector2.Zero, Vector2.UnitX, Vector2.One, Vector2.UnitY]);
            indices.AddRange([0,1,2, 0,2,3]);
        }
        else
        {
            const int segments = 32, sides = 16;
            for (int i = 0; i <= segments; i++)
            for (int j = 0; j <= sides; j++)
            {
                float u = (float)i / segments, v = (float)j / sides;
                var (z, x) = MathF.SinCos(MathF.Tau * u);
                var (y, radius) = MathF.SinCos(MathF.Tau * v);
                Vector3 normal = new(x * radius, y, z * radius);
                positions.Add(new Vector3(x, 0, z) * .30f + normal * (.10f + id * .005f));
                normals.Add(normal);
                uv.Add(new(u, v));
                if (i == 0 || j == 0) continue;
                int d = positions.Count - 1, b = d - sides - 1;
                indices.AddRange([(ushort)(b-1), (ushort)b, (ushort)d, (ushort)(b-1), (ushort)d, (ushort)(d-1)]);
            }
        }

        string uri = name + ".bin";
        using var buffer = File.Create(Path.Combine(directory, uri));
        using var writer = new BinaryWriter(buffer);
        foreach (var p in positions) { writer.Write(p.X); writer.Write(p.Y); writer.Write(p.Z); }
        foreach (var n in normals) { writer.Write(n.X); writer.Write(n.Y); writer.Write(n.Z); }
        foreach (var p in uv) { writer.Write(p.X); writer.Write(p.Y); }
        foreach (ushort index in indices) writer.Write(index);
        writer.Flush();
        int count = positions.Count;
        object View(int offset, int bytes) => new { buffer = 0, byteOffset = offset, byteLength = bytes };
        static float[] Components(Vector3 v) => [v.X, v.Y, v.Z];
        var min = Components(positions.Aggregate(Vector3.Min));
        var max = Components(positions.Aggregate(Vector3.Max));
        bool full = swatch || id < 5;
        int maps = swatch || !full ? 1 : 5;
        float[] tint = swatch ? new[] { 1f-id, (float)id, 0, 1 } : [.15f + id*.08f, .7f - id*.05f, .4f, 1];
        object Map(int slot) => new { index = swatch ? 0 : slot };
        var pbr = new Dictionary<string, object>
        {
            ["baseColorFactor"] = tint, ["baseColorTexture"] = Map(0),
            ["metallicFactor"] = swatch ? 0 : .35f, ["roughnessFactor"] = 1
        };
        var material = new Dictionary<string, object>
        {
            ["pbrMetallicRoughness"] = pbr, ["alphaMode"] = swatch || id == 0 ? "MASK" : "OPAQUE"
        };
        if (full)
        {
            pbr.Add("metallicRoughnessTexture", Map(1));
            material.Add("normalTexture", Map(2));
            material.Add("occlusionTexture", Map(3));
            material.Add("emissiveTexture", Map(4));
            if (!swatch) material.Add("emissiveFactor", new[] { .1, .1, .1 });
        }
        var primitive = new { attributes = new { POSITION = 0, NORMAL = 1, TEXCOORD_0 = 2 }, indices = 3, material = 0 };
        var document = new
        {
            asset = new { version = "2.0" }, scenes = new[] { new { nodes = new[] { 0 } } },
            nodes = new[] { new { mesh = 0 } }, meshes = new[] { new { primitives = new[] { primitive } } },
            materials = new[] { material },
            images = Enumerable.Range(0, maps).Select(i => new { uri = $"map{i}.png" }),
            textures = Enumerable.Range(0, maps).Select(source => new { source }),
            buffers = new[] { new { uri, byteLength = buffer.Length } },
            bufferViews = new[] { View(0, count*12), View(count*12, count*12), View(count*24, count*8),
                View(count*32, indices.Count*2) },
            accessors = new object[]
            {
                new { bufferView = 0, componentType = 5126, count, type = "VEC3", min, max },
                new { bufferView = 1, componentType = 5126, count, type = "VEC3" },
                new { bufferView = 2, componentType = 5126, count, type = "VEC2" },
                new { bufferView = 3, componentType = 5123, count = indices.Count, type = "SCALAR" }
            }
        };
        File.WriteAllText(Path.Combine(directory, name + ".gltf"), JsonSerializer.Serialize(document));
    }
}
