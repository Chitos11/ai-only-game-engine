using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Engine.Core;

public sealed partial class ComponentRegistry
{
    // Only mixed objects need child origins. A whole inherited subtree has one source prefix.
    private sealed record Part(JsonElement Value, SceneLocation At, Dictionary<string, Part>? Children = null)
    {
        public Part Child(JsonProperty field) =>
            Children?[field.Name] ?? new(field.Value, At.Field(field.Name));

        public Part Merge(Part patch, Type type)
        {
            if (Value.ValueKind != JsonValueKind.Object || patch.Value.ValueKind != JsonValueKind.Object)
                return patch;
            var info = SceneJson.GetTypeInfo(Nullable.GetUnderlyingType(type) ?? type);
            if (info.Kind != JsonTypeInfoKind.Object) return patch; // Dictionaries are atomic.
            if (patch.Value.GetPropertyCount() == 0) return this;

            var fields = new Dictionary<string, Part>(StringComparer.Ordinal);
            foreach (var field in Value.EnumerateObject()) fields.Add(field.Name, Child(field));
            foreach (var field in patch.Value.EnumerateObject())
            {
                var next = patch.Child(field);
                fields[field.Name] = fields.TryGetValue(field.Name, out var previous)
                    ? previous.Merge(next, info.Properties.First(p => p.Name == field.Name).PropertyType)
                    : next;
            }
            var merged = JsonSerializer.SerializeToElement(fields.ToDictionary(p => p.Key, p => p.Value.Value));
            return new(merged, patch.At, fields);
        }

        public void Bind(SceneValidation errors, SceneLocation target)
        {
            errors.SetOrigin(target, At);
            if (Children != null)
                foreach (var (name, child) in Children) child.Bind(errors, target.Field(name));
        }
    }

    private sealed partial class SceneReader
    {
        private const int MaxDepth = 16;
        private readonly Dictionary<string, Layer> _prefabs = new(StringComparer.Ordinal);

        private sealed class Layer(SceneLocation at)
        {
            public SceneLocation At { get; } = at;
            public string? Parent { get; set; }
            // A null part has already failed input validation at its declaration.
            public Dictionary<string, Part?> Components { get; } = new(StringComparer.Ordinal);
            public Dictionary<string, SceneLocation> Remove { get; } = new(StringComparer.Ordinal);
            public int Depth { get; set; }
            public Dictionary<string, Part?>? Resolved { get; set; }
        }

        private Layer ReadLayer(JsonElement data, SceneLocation at, bool isEntity)
        {
            var layer = new Layer(at);
            foreach (var (key, field, child) in Fields(data, at))
            {
                switch (key)
                {
                    case "id" when isEntity: break;
                    case "prefab":
                        if (field.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(field.GetString()))
                            _errors.Add(child, "Expected a non-empty prefab name.");
                        else layer.Parent = field.GetString();
                        break;
                    case "remove":
                        if (!data.TryGetProperty("prefab", out _))
                            _errors.Add(child, "Removal requires a base prefab.");
                        else if (field.ValueKind != JsonValueKind.Array)
                            _errors.Add(child, "Expected an array of component names.");
                        else
                        {
                            int i = 0;
                            foreach (var name in field.EnumerateArray())
                            {
                                var where = child.Index(i++);
                                if (name.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(name.GetString()))
                                    _errors.Add(where, "Expected a component name.");
                                else if (!layer.Remove.TryAdd(name.GetString()!, where))
                                    _errors.Add(where, "Duplicate removal.");
                            }
                        }
                        break;
                    case "components":
                        foreach (var (entry, value, location) in Entries(field, child, false))
                        {
                            int before = _errors.Count;
                            if (entry.Checks.SaveError is { } reason) _errors.Add(location, reason);
                            else CheckInput(value, entry.Type, location, partial: true);
                            layer.Components.Add(entry.Name, _errors.Count == before ? new(value, location) : null);
                        }
                        break;
                    default:
                        _errors.Add(child, isEntity ? "Unknown entity field." : "Unknown prefab field.",
                            isEntity ? ["id", "prefab", "remove", "components"] : ["prefab", "remove", "components"]);
                        break;
                }
            }
            return layer;
        }

        private void ReadPrefabs(JsonElement data)
        {
            foreach (var (name, value, at) in Fields(data, new("$.prefabs"), names: true))
            {
                var location = at with { Component = null, Prefab = name };
                if (string.IsNullOrWhiteSpace(name)) _errors.Add(location, "Expected a non-empty prefab name.");
                _prefabs.Add(name, ReadLayer(value, location, isEntity: false));
            }

            // Walk each single-parent chain iteratively, then resolve it from the base up.
            // Negative depth marks a broken chain, so neither cycles nor their users cascade.
            foreach (var (name, layer) in _prefabs)
            {
                if (layer.Depth != 0) continue;
                var chain = new List<string>();
                var seen = new Dictionary<string, int>(StringComparer.Ordinal);
                string? current = name;
                Layer? parent = null;
                bool broken = false;
                while (current != null)
                {
                    if (!_prefabs.TryGetValue(current, out var next))
                    {
                        UnknownParent(_prefabs[chain[^1]], current);
                        broken = true;
                        break;
                    }
                    if (next.Depth != 0)
                    {
                        broken = next.Depth < 0;
                        parent = next;
                        break;
                    }
                    if (!seen.TryAdd(current, chain.Count))
                    {
                        var cycle = string.Join(" -> ", chain.Skip(seen[current]).Append(current));
                        _errors.Add(_prefabs[chain[^1]].At.Field("prefab"), $"Prefab cycle: {cycle}.");
                        broken = true;
                        break;
                    }
                    chain.Add(current);
                    current = next.Parent;
                }
                for (int i = chain.Count - 1; i >= 0; i--)
                {
                    var item = _prefabs[chain[i]];
                    if (!broken && parent?.Depth == MaxDepth)
                    {
                        _errors.Add(item.At.Field("prefab"), $"Prefab inheritance exceeds {MaxDepth} levels.");
                        broken = true;
                    }
                    item.Depth = broken ? -1 : (parent?.Depth ?? 0) + 1;
                    if (!broken) item.Resolved = Combine(item, parent);
                    parent = item;
                }
            }
        }

        private void UnknownParent(Layer layer, string name) =>
            _errors.Add(layer.At.Field("prefab"), $"Unknown prefab '{name}'.");

        private Dictionary<string, Part?> Combine(Layer layer, Layer? parent)
        {
            if (parent?.Resolved is not { } inherited) return layer.Components;
            if (layer.Components.Count == 0 && layer.Remove.Count == 0) return inherited;
            var result = new Dictionary<string, Part?>(StringComparer.Ordinal);
            foreach (var (name, at) in layer.Remove)
            {
                if (!inherited.ContainsKey(name)) _errors.Add(at, $"No inherited component '{name}' to remove.");
                else if (layer.Components.ContainsKey(name)) _errors.Add(at, $"Cannot remove and define '{name}'.");
            }
            // Replacements keep their original slots. Newly introduced components follow in file order.
            foreach (var (name, part) in inherited)
                if (!layer.Remove.ContainsKey(name)) result.Add(name, part);
            foreach (var (name, patch) in layer.Components)
            {
                if (layer.Remove.ContainsKey(name)) continue;
                if (!result.TryGetValue(name, out var previous)) result.Add(name, patch);
                else result[name] = patch == null ? null : previous?.Merge(patch, registry._names[name].Type);
            }
            return result;
        }

        private void InstallLayer(Layer layer, Entity? entity)
        {
            Layer? parent = null;
            if (layer.Parent is { } name && !_prefabs.TryGetValue(name, out parent))
                UnknownParent(layer, name);
            if (parent == null || parent.Depth < 0) return;
            foreach (var (key, part) in Combine(layer, parent))
            {
                if (part == null) continue;
                var at = layer.At.Field("components").Named(key);
                part.Bind(_errors, at);
                var entry = registry._names[key];
                if (ReadValue(entry, part.Value, at) is { } value && entity != null)
                    entry.Install(_world, entity, value);
            }
        }
    }
}
