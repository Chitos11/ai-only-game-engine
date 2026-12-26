using System.Text.Json;

namespace Engine.Core;

public sealed record InspectedPrefab(string? Prefab, IReadOnlyDictionary<string, JsonElement> Components,
    IReadOnlyList<string> Entities);
public sealed record SceneInspection(int EntityCount, IReadOnlyDictionary<string, InspectedPrefab> Prefabs,
    InspectedEntity? Entity, IReadOnlyDictionary<string, string> Sources);

public sealed partial class ComponentRegistry
{
    // The loader keeps no DOM or provenance graph alive for normal play. Reuse the exact source
    // passed to LoadScene, including for games with in-memory scenes or logical filenames.
    internal SceneInspection InspectScene(string source, string? id)
    {
        using var doc = JsonDocument.Parse(source);
        return new SceneReader(this).Inspect(doc.RootElement, id);
    }

    private sealed partial class SceneReader
    {
        public SceneInspection Inspect(JsonElement root, string? wanted)
        {
            root.TryGetProperty("types", out _types);
            if (root.TryGetProperty("prefabs", out var definitions)) ReadPrefabs(definitions);
            var users = _prefabs.Keys.ToDictionary(key => key, _ => new List<string>());
            InspectedEntity? selected = null;
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            int index = 0;
            foreach (var item in root.GetProperty("entities").EnumerateArray())
            {
                var id = item.GetProperty("id").GetString()!;
                var at = new SceneLocation("$.entities", id).Index(index++);
                string? parent = item.TryGetProperty("prefab", out var name) ? name.GetString() : null;
                for (var key = parent; key != null; key = _prefabs[key].Parent)
                    users[key].Add(id);
                if (id != wanted) continue;

                var layer = ReadLayer(item, at, isEntity: true);
                var parts = Combine(layer, parent == null ? null : _prefabs[parent]);
                // Startup code may already have changed or removed the entity. Read the
                // selected components from the same merged input that supplies their paths.
                var components = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var (key, part) in parts)
                {
                    if (part == null) continue;
                    var location = at.Field("components").Named(key);
                    if (ReadValue(registry._names[key], part.Value, location, out var value) == null) continue;
                    components.Add(key, value);
                    Sources(new SceneLocation("components").Named(key), part, value, sources);
                }
                _errors.ThrowIfInvalid();
                selected = new(id, components);
            }
            if (wanted != null && selected == null) throw new KeyNotFoundException($"Unknown scene entity '{wanted}'.");
            var prefabs = _prefabs.ToDictionary(p => p.Key, p => new InspectedPrefab(p.Value.Parent,
                p.Value.Resolved!.ToDictionary(c => c.Key, c => c.Value!.Value.Clone()), users[p.Key]));
            return new(index, prefabs, selected, sources);
        }

        private static void Sources(SceneLocation path, Part? part, JsonElement actual, Dictionary<string, string> sources)
        {
            if (actual.ValueKind == JsonValueKind.Object && actual.GetPropertyCount() != 0)
            {
                foreach (var field in actual.EnumerateObject())
                {
                    Part? next = null;
                    if (part != null && part.Value.TryGetProperty(field.Name, out var child))
                        next = part.Children?[field.Name] ?? new(child, part.At.Field(field.Name));
                    Sources(path.Field(field.Name), next, field.Value, sources);
                }
            }
            else if (actual.ValueKind == JsonValueKind.Array && actual.GetArrayLength() != 0)
            {
                for (int i = 0; i < actual.GetArrayLength(); i++)
                    Sources(path.Index(i), part == null ? null : new(part.Value[i], part.At.Index(i)), actual[i], sources);
            }
            else if (part == null) sources.Add(path.Path, "default");
            else if (part.At.Entity == null) sources.Add(path.Path, part.At.Path);
        }
    }
}
