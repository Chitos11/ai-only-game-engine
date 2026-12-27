using System.Text;
using System.Text.Json;

namespace Engine.Core;

public sealed partial class ComponentRegistry
{
    private Action<World, SceneValidation>? _validators;

    /// <summary>Check registered components together, before the game's own scene rules.</summary>
    public void AddSceneValidator(Action<World, SceneValidation> validate)
    {
        ArgumentNullException.ThrowIfNull(validate);
        _validators += validate;
    }

    /// <summary>Read a scene into a fresh world. Rules can inspect the valid subset to report independent errors.</summary>
    public World CreateWorldFromScene(string json, Action<World, SceneValidation>? validate = null)
    {
        JsonDocument document;
        try
        {
            // JsonDocument defers decoding escapes until a property name or ID is accessed.
            // Catch lone surrogate escapes as input errors before validating any game rules.
            if (json.Contains("\\u", StringComparison.Ordinal))
            {
                var bytes = Encoding.UTF8.GetBytes(json);
                var tokens = new Utf8JsonReader(bytes);
                while (tokens.Read())
                {
                    if (!tokens.ValueIsEscaped) continue;
                    try { _ = tokens.GetString(); }
                    catch (InvalidOperationException)
                    {
                        throw new SceneLoadException(1, [new("$", $"Invalid Unicode in string at byte {tokens.TokenStartIndex + 1}.")]);
                    }
                }
                document = JsonDocument.Parse(bytes);
            }
            else document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new SceneLoadException(1, [new("$", $"Invalid JSON at line {ex.LineNumber + 1}, byte {ex.BytePositionInLine + 1}.")]);
        }

        using (document)
        {
            var reader = new SceneReader(this);
            return reader.Read(document.RootElement, validate);
        }
    }

    private sealed partial class SceneReader(ComponentRegistry registry)
    {
        private readonly World _world = new();
        private readonly SceneValidation _errors = new();
        private JsonElement _types;

        public World Read(JsonElement root, Action<World, SceneValidation>? validate)
        {
            if (root.ValueKind != JsonValueKind.Object)
                throw new SceneLoadException(1, [new("$", "Expected a scene object.")]);

            // Look ahead without consuming the types map. Errors are emitted in file order.
            root.TryGetProperty("types", out _types);
            if (!root.TryGetProperty("format", out _))
                _errors.Add(new("$.format"), "Required scene format is missing. Use format 1.");
            // Definitions and references may occur in either order.
            if (root.TryGetProperty("prefabs", out var prefabs)) ReadPrefabs(prefabs);
            foreach (var (key, data, location) in Fields(root, new("$")))
            {
                switch (key)
                {
                    case "format":
                        if (!Integer(data, 1)) _errors.Add(location, "Expected scene format 1.");
                        break;
                    case "types": ReadMap(data, location, null); break;
                    case "prefabs": break;
                    case "resources": ReadMap(data, location, true); break;
                    case "entities": ReadEntities(data, location); break;
                    default:
                        _errors.Add(location, "Unknown scene field.", ["format", "types", "resources", "entities"]);
                        break;
                }
            }
            if (!root.TryGetProperty("resources", out _)) _errors.Add(new("$.resources"), "Missing resources object.");
            if (!root.TryGetProperty("entities", out _)) _errors.Add(new("$.entities"), "Missing entities array.");
            _errors.HasInputErrors = _errors.Count != 0;
            registry._validators?.Invoke(_world, _errors);
            _errors.HasInputErrors = _errors.Count != 0;
            validate?.Invoke(_world, _errors);
            _errors.ThrowIfInvalid();
            return _world;
        }

        private static bool Integer(JsonElement data, int expected) =>
            data.ValueKind == JsonValueKind.Number && data.TryGetInt32(out int value) && value == expected;

        private IEnumerable<(string Key, JsonElement Data, SceneLocation Location)> Fields(
            JsonElement obj, SceneLocation parent, bool names = false)
        {
            if (obj.ValueKind != JsonValueKind.Object)
            {
                _errors.Add(parent, "Expected an object.");
                yield break;
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in obj.EnumerateObject())
            {
                var at = names ? parent.Named(property.Name) : parent.Field(property.Name);
                _errors.Mark(at);
                if (!seen.Add(property.Name)) _errors.Add(at, "Duplicate property.");
                else yield return (property.Name, property.Value, at);
            }
        }

        private void ReadEntities(JsonElement data, SceneLocation location)
        {
            if (data.ValueKind != JsonValueKind.Array)
            {
                _errors.Add(location, "Expected an entity array in spawn order.");
                return;
            }
            int index = 0;
            foreach (var item in data.EnumerateArray())
            {
                var at = location.Index(index++);
                if (item.ValueKind != JsonValueKind.Object)
                {
                    _errors.Add(at, "Expected an entity object.");
                    continue;
                }
                bool hasId = item.TryGetProperty("id", out var value);
                string? id = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                at = at with { Entity = id };
                bool validId = !string.IsNullOrWhiteSpace(id);
                Entity? entity = validId && _errors.RegisterEntity(at) ? _world.Spawn(id!) : null;
                if (item.TryGetProperty("prefab", out _))
                {
                    var layer = ReadLayer(item, at, isEntity: true);
                    if (!hasId) _errors.Add(at.Field("id"), "Missing entity ID.");
                    else if (!validId) _errors.Add(at.Field("id"), "Expected a non-empty string ID.");
                    else if (entity == null) _errors.Add(at.Field("id"), "Duplicate entity ID.");
                    InstallLayer(layer, entity);
                    continue;
                }
                foreach (var (key, field, child) in Fields(item, at))
                {
                    switch (key)
                    {
                        case "id":
                            if (!validId) _errors.Add(child, "Expected a non-empty string ID.");
                            else if (entity == null) _errors.Add(child, "Duplicate entity ID.");
                            break;
                        case "components": ReadMap(field, child, false, entity); break;
                        case "remove": _errors.Add(child, "Removal requires a base prefab."); break;
                        default: _errors.Add(child, "Unknown entity field.", ["id", "components"]); break;
                    }
                }
                if (!hasId) _errors.Add(at.Field("id"), "Missing entity ID.");
                if (!item.TryGetProperty("components", out _))
                    _errors.Add(at.Field("components"), "Missing components object.");
            }
        }

        // null selects the shared version map, true resources, false entity components.
        private void ReadMap(JsonElement map, SceneLocation parent, bool? resource, Entity? entity = null)
        {
            foreach (var (entry, data, at) in Entries(map, parent, resource))
                if (ReadValue(entry, data, at) is { } value && (entry.Resource || entity != null))
                    entry.Install(_world, entity, value);
        }

        private IEnumerable<(Entry Entry, JsonElement Data, SceneLocation At)> Entries(
            JsonElement map, SceneLocation parent, bool? resource)
        {
            foreach (var (name, data, at) in Fields(map, parent, names: true))
            {
                if (!registry._names.TryGetValue(name, out var entry) ||
                    (resource != null && entry.Resource != resource))
                {
                    string kind = resource switch { true => "resource", false => "component", _ => "type" };
                    _errors.Add(at, $"Unknown {kind} name.", registry.SceneEntries
                        .Where(e => resource == null || e.Resource == resource).Select(e => e.Name).ToArray());
                    continue;
                }
                if (entry.RuntimeOnly)
                {
                    _errors.Add(at, "This is runtime-only state. Remove it from the scene.");
                    continue;
                }
                if (resource == null)
                {
                    if (entry.Checks.SaveError is { } reason) _errors.Add(at, reason);
                    else if (!Integer(data, entry.Version)) _errors.Add(at, $"Expected version {entry.Version}.");
                    continue;
                }
                if (entry.Version != 1 && (_types.ValueKind != JsonValueKind.Object || !_types.TryGetProperty(name, out _)))
                    _errors.Add(at, $"Missing version defaults to 1. Set types['{name}'] to {entry.Version}.");

                yield return (entry, data, at);
            }
        }
    }
}
