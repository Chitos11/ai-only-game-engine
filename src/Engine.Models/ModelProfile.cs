using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Cli;

namespace Engine.Models;

/// <summary>One immutable set of static models per launch or --data binding.</summary>
public sealed class ModelProfile(string manifest) : ModelSource
{
    private sealed record Entry(string Name, string File, Model3D Model, string[] Files);
    private readonly Lazy<Dictionary<string, Entry>> original = new(() => new FilesReader().Read(manifest));
    private readonly ConditionalWeakTable<GameData, Dictionary<string, Entry>> cache = new();

    internal override string Manifest => GameData.Resolve(manifest);
    private Dictionary<string, Entry> Entries => GameData.Current is { } scope
        ? cache.GetValue(scope, _ => new FilesReader().Read(Manifest)) : original.Value;

    public Model3D this[string name] => Find(name).Model;
    public IReadOnlyCollection<string> Names => Entries.Keys;

    private Entry Find(string name) => Entries.TryGetValue(name, out var entry) ? entry :
        throw new AssetManifestException("model", 1, [new("--name", $"Unknown model '{name}'.",
            ImageError.Suggestions(name, Names), Names.Count)]);

    internal override IReadOnlyCollection<string> LoadNames() => Names;
    internal override IEnumerable<string> Files() =>
        Entries.Values.SelectMany(entry => entry.Files).Prepend(Path.GetFullPath(Manifest)).Distinct(StringComparer.Ordinal);
    internal override void Inspect(Action<string, string?, string?> visit) => new FilesReader().Read(Manifest, visit);

    private sealed class FilesReader : AssetManifest
    {
        public Dictionary<string, Entry> Read(string manifest, Action<string, string?, string?>? visit = null)
        {
            Dictionary<string, Entry> entries = new(StringComparer.Ordinal);
            try
            {
                string full = Path.GetFullPath(manifest), directory = Path.GetDirectoryName(full)!;
                using var stream = File.OpenRead(AssetPath.Resolve(directory, Path.GetFileName(full), "Model", "JSON"));
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;
                if (Object(root, "$", "format", "models"))
                {
                    if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number ||
                        !format.TryGetInt32(out var version) || version != 1)
                        Error("$.format", "Expected 1.");
                    root.TryGetProperty("models", out var models);
                    foreach (var (name, value, path) in Entries(models, "$.models"))
                    {
                        if (!Object(value, path, "file")) continue;
                        string? file = value.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String
                            ? f.GetString() : null;
                        if (string.IsNullOrWhiteSpace(file))
                        {
                            Error(path + ".file", "Expected a relative .glb or .gltf path.");
                            continue;
                        }

                        var reader = new ModelReader();
                        Model3D model;
                        try { model = reader.Read(directory, file); }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            // SharpGLTF reports structural, accessor and binary failures through different exceptions.
                            string message = ex.GetBaseException().Message.Replace(directory, "<data>");
                            string reason = $"{name} ({file}): glTF {message[..Math.Min(message.Length, 512)]}";
                            if (visit != null) visit(name, file, reason);
                            else Error(path + ".file", reason);
                            continue;
                        }
                        if (visit == null) entries[name] = new(name, file, model, reader.Paths.ToArray());
                        else
                            foreach (var item in reader.Paths)
                                visit(name, Path.GetRelativePath(directory, item), null);
                    }
                }
            }
            catch (InvalidDataException ex) { Error("$", ex.Message); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { Error("$", "Invalid model manifest JSON."); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Error("$", "Missing or unreadable model manifest.");
            }
            if (count > 0) throw new AssetManifestException("model", count, errors);
            return entries;
        }
    }

    internal override JsonNode Schema() => JsonNode.Parse("""
        {"type":"object","required":["format","models"],"additionalProperties":false,
         "properties":{"format":{"const":1},"models":{"type":"object","propertyNames":{"pattern":"^[^/]*[^/\\s][^/]*$"},
          "additionalProperties":{"type":"object","required":["file"],"additionalProperties":false,
           "properties":{"file":{"type":"string","pattern":"\\S","description":"Case-sensitive relative .glb or .gltf path."}}}}}}
        """)!;

    private static float[] Values(Vector3 v) => [v.X, v.Y, v.Z];
    private static float[] Matrix(Matrix4x4 m) =>
        [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
         m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];

    private static object Bounds(Model3D model) => new { min = Values(model.Min), max = Values(model.Max) };

    internal override object Query(Dictionary<string, string> options)
    {
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");
        if (!options.TryGetValue("--name", out var name))
        {
            int left = Math.Max(0, Math.Max(0, Names.Count - from) - limit);
            return new
            {
                ok = true, total = Names.Count, from, limit, remaining = left,
                next = left > 0 ? $"--from {from + limit} --limit {limit}" : null,
                models = Entries.Values.OrderBy(e => e.Name, StringComparer.Ordinal).Skip(from).Take(limit)
                    .Select(e => new { e.Name, e.File, triangles = e.Model.TriangleCount, bounds = Bounds(e.Model), notes = e.Model.Notes.Length })
            };
        }

        var entry = Find(name);
        var model = entry.Model;
        int total = model.Nodes.Length + model.Primitives.Length + model.Materials.Length + model.Images.Length + model.Notes.Length;
        int remaining = Math.Max(0, Math.Max(0, total - from) - limit);
        int offset = 0;
        string key = name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')
            ? name : "'" + name.Replace("'", "'\"'\"'") + "'";
        return new
        {
            ok = true, entry.Name, entry.File, triangles = model.TriangleCount, bounds = Bounds(model),
            total, from, limit, remaining, next = remaining > 0 ? $"--name {key} --from {from + limit} --limit {limit}" : null,
            nodes = Page(model.Nodes).Select(n => new { n.Index, n.Name, n.Parent, world = Matrix(n.World), n.Mesh }),
            primitives = Page(model.Primitives).Select(p => new
            {
                p.Mesh, p.Index, vertices = p.Geometry.Positions.Length, triangles = p.Geometry.TriangleCount, p.Material,
                normals = !p.Normals.IsEmpty, uv0 = !p.UV0.IsEmpty
            }),
            materials = Page(model.Materials).Select(m => new
            {
                m.Name, baseColor = new[] { m.BaseColor.X, m.BaseColor.Y, m.BaseColor.Z, m.BaseColor.W },
                m.Metallic, m.Roughness, emissive = Values(m.Emissive), m.AlphaMode, m.AlphaCutoff, m.DoubleSided,
                m.BaseColorImage, m.MetallicRoughnessImage, m.NormalImage, m.OcclusionImage, m.EmissiveImage
            }),
            images = Page(model.Images), notes = Page(model.Notes)
        };

        IEnumerable<T> Page<T>(IReadOnlyCollection<T> items)
        {
            int start = offset;
            offset += items.Count;
            return items.Skip(Math.Max(0, from - start)).Take(Math.Max(0, limit - Math.Max(0, start - from)));
        }

        int Number(string key, int fallback)
        {
            if (!options.TryGetValue(key, out var text)) return fallback;
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) return value;
            throw new ArgumentException($"{key} must be a non-negative integer.");
        }
    }
}
