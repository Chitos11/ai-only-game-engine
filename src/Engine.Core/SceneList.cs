using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Engine.Core;

/// <summary>A string property or field naming a destination in the same scene list.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SceneReferenceAttribute : Attribute;

public sealed record SceneSummary(int Entities, string Hash, IReadOnlyList<string> References);

/// <summary>Frozen texts and content fingerprints. No paths are consulted after parsing.</summary>
public sealed class SceneList
{
    public string Start { get; }
    public string Hash { get; }
    public IReadOnlyDictionary<string, string> Hashes { get; }
    internal IReadOnlyDictionary<string, string> Sources { get; }

    private SceneList(string start, Dictionary<string, string> sources)
    {
        Start = start;
        Sources = new ReadOnlyDictionary<string, string>(sources);
        Hashes = new ReadOnlyDictionary<string, string>(sources.ToDictionary(p => p.Key,
            p => SceneHash.Compute(Encoding.UTF8.GetBytes(p.Value))));
        Hash = SceneHash.Compute(Encoding.UTF8.GetBytes(GameJson.Write(new { start, scenes = Hashes })));
    }

    public static JsonNode Schema() => JsonNode.Parse("""
        {"type":"object","required":["format","start","scenes"],"additionalProperties":false,
         "properties":{"format":{"const":1},"start":{"type":"string","pattern":"\\S"},
         "scenes":{"type":"object","minProperties":1,"propertyNames":{"pattern":"\\S"},
                   "additionalProperties":{"type":"string","pattern":"\\S"}}}}
        """)!;

    internal static SceneLoadException Error(string path, string message, string? scene = null,
        IReadOnlyList<string>? allowed = null) => new(1, [new(path, message, Allowed: allowed, Scene: scene)]);

    /// <summary>Returns null for ordinary scenes, leaving syntax diagnostics to the game's loader.</summary>
    public static SceneList? Parse(string json, Func<string, string> readScene)
    {
        var manifest = ParseManifest(json);
        if (manifest == null) return null;
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, path) in manifest.Files)
        {
            try { sources.Add(name, readScene(path)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
                or ArgumentException or NotSupportedException)
            {
                throw Error(Location(name), ex is InvalidDataException ? ex.Message : "Cannot read scene file.", name);
            }
        }
        return new(manifest.Start, sources);
    }

    private static string Location(string name) => new SceneLocation("$.scenes").Named(name).Path;

    public sealed record Manifest(string Start, IReadOnlyDictionary<string, string> Files);

    /// <summary>Validate the list without requiring every referenced scene to be readable.</summary>
    public static Manifest? ParseManifest(string json)
    {
        JsonElement root;
        try { root = JsonElement.Parse(json); }
        catch (JsonException) { return null; }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("scenes", out var map)) return null;
        try
        {
            HashSet<string> seen = new(StringComparer.Ordinal);
            foreach (var field in root.EnumerateObject())
            {
                if (field.Name is not ("format" or "start" or "scenes") || !seen.Add(field.Name))
                    throw Error(new SceneLocation("$").Field(field.Name).Path, "Unexpected or duplicate list field.");
            }
            if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number ||
                !format.TryGetInt32(out int version) || version != 1)
                throw Error("$.format", "Expected scene list format 1.");
            if (map.ValueKind != JsonValueKind.Object || map.GetPropertyCount() == 0)
                throw Error("$.scenes", "Expected a non-empty map of scene names to files.");
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var item in map.EnumerateObject())
            {
                string at = Location(item.Name);
                if (string.IsNullOrWhiteSpace(item.Name) || item.Value.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(item.Value.GetString()))
                    throw Error(at, "Expected a scene name and a relative file name.", item.Name);
                if (!files.TryAdd(item.Name, item.Value.GetString()!))
                    throw Error(at, "Duplicate scene name.", item.Name);
            }
            string? start = root.TryGetProperty("start", out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString() : null;
            if (start == null || !files.ContainsKey(start))
                throw Error("$.start", "Expected the name of a scene in the list.", start, files.Keys.ToArray());

            return new(start, files);
        }
        catch (InvalidOperationException) { throw Error("$", "Invalid string in scene list."); }
    }

    internal string Select(string? name)
    {
        if (name == null) return Start;
        if (!Sources.ContainsKey(name))
            throw Error("--start-scene", $"Unknown scene '{name}'.", name, Sources.Keys.ToArray());
        return name;
    }
}
