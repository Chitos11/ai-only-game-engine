using System.Text.Json.Nodes;
using System.Text.Json.Schema;

namespace Engine.Core;

public sealed partial class ComponentRegistry
{
    private IEnumerable<Entry> SceneEntries => _names.Values
        .Where(e => !e.RuntimeOnly && e.Checks.SaveError == null)
        .OrderBy(e => e.Name, StringComparer.Ordinal);

    /// <summary>Build a standalone schema. Inspection and snapshot registrations remain unchanged.</summary>
    public JsonObject DescribeScene()
    {
        var types = new JsonObject();
        var components = new JsonObject();
        var patches = new JsonObject();
        var resources = new JsonObject();
        var versions = new JsonArray();
        const string partialPath = "#/properties/entities/items/properties/components";
        const string fullPath = "#/properties/entities/items/else/properties/components";
        foreach (var entry in SceneEntries)
        {
            types.Add(entry.Name, new JsonObject { ["type"] = "integer", ["const"] = entry.Version });
            var schema = SceneJson.GetJsonSchemaAsNode(entry.Type, SchemaOptions);
            string prefix = entry.Resource ? "#/properties/resources" : fullPath;
            GameJson.Rebase(schema, $"{prefix}/properties/{entry.Name}");
            (entry.Resource ? resources : components).Add(entry.Name, schema);
            if (!entry.Resource)
            {
                string path = "/properties/" + entry.Name;
                patches.Add(entry.Name, PartialSchema(schema, fullPath + path, partialPath + path));
            }

            // Missing versions mean 1. Require a version only when a newer type is actually used.
            if (entry.Version == 1) continue;
            var present = new JsonObject { ["required"] = new JsonArray(entry.Name) };
            // A version is required even in a definition with no users. Negating "every
            // property lacks this component" checks dynamic prefab names without listing them.
            var uses = entry.Resource ? With("resources", present) : new JsonObject
            {
                ["anyOf"] = new JsonArray(
                    With("entities", new JsonObject { ["contains"] = With("components", present) }),
                    With("prefabs", new JsonObject { ["not"] = new JsonObject
                    {
                        ["additionalProperties"] = new JsonObject { ["not"] = With("components", present.DeepClone()) }
                    } }))
            };
            versions.Add(new JsonObject
            {
                ["if"] = uses,
                ["then"] = With("types", new JsonObject { ["required"] = new JsonArray(entry.Name) })
            });
        }

        var entity = Layer(Closed(patches), entity: true);
        entity["if"] = new JsonObject { ["required"] = new JsonArray("prefab") };
        entity["else"] = With("components", Closed(components));
        var definitions = new JsonObject
        {
            ["type"] = "object", ["propertyNames"] = Name(),
            ["additionalProperties"] = Layer(new JsonObject { ["$ref"] = partialPath }, entity: false)
        };
        var scene = Closed(new JsonObject
        {
            ["format"] = new JsonObject { ["type"] = "integer", ["const"] = 1 },
            ["types"] = Closed(types),
            ["prefabs"] = definitions,
            ["resources"] = Closed(resources),
            ["entities"] = new JsonObject { ["type"] = "array", ["items"] = entity }
        }, "format", "resources", "entities");
        scene["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        if (versions.Count > 0) scene["allOf"] = versions;
        return scene;

        static JsonObject Name() => new() { ["type"] = "string", ["pattern"] = @"\S" };

        JsonObject Layer(JsonObject map, bool entity)
        {
            var fields = new JsonObject { ["prefab"] = Name(), ["components"] = map };
            if (entity) fields["id"] = Name();
            var names = new JsonArray();
            var conflicts = new JsonArray();
            foreach (var (name, _) in components)
            {
                names.Add(name);
                conflicts.Add(new JsonObject
                {
                    ["if"] = With("remove", new JsonObject { ["contains"] = new JsonObject { ["const"] = name } }),
                    ["then"] = new JsonObject { ["not"] = With("components",
                        new JsonObject { ["required"] = new JsonArray(name) }) }
                });
            }
            fields["remove"] = new JsonObject
            {
                ["type"] = "array", ["uniqueItems"] = true,
                ["items"] = names.Count == 0 ? false : new JsonObject { ["enum"] = names }
            };
            var layer = Closed(fields, entity ? ["id"] : []);
            layer["dependentRequired"] = new JsonObject { ["remove"] = new JsonArray("prefab") };
            if (conflicts.Count != 0) layer["allOf"] = conflicts;
            return layer;
        }

        static JsonObject Closed(JsonObject properties, params string[] required)
        {
            var result = new JsonObject
            {
                ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false
            };
            if (required.Length > 0) result["required"] = new JsonArray(required.Select(s => (JsonNode)s).ToArray());
            return result;
        }

        static JsonObject With(string name, JsonNode constraint) => new()
        {
            ["required"] = new JsonArray(name), ["properties"] = new JsonObject { [name] = constraint }
        };
    }

    // Only object members are mergeable. Keep array items and dictionary values (and all
    // references inside them) pointed at the strict schema for complete replacements.
    private static JsonNode PartialSchema(JsonNode schema, string full, string partial)
    {
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        var result = schema.DeepClone();
        Visit(result, full, partial);
        return result;

        void Visit(JsonNode? node, string source, string target)
        {
            if (node is not JsonObject obj) return;
            if (obj["$ref"] is JsonValue reference)
            {
                source = reference.GetValue<string>();
                if (copies.TryGetValue(source, out var existing))
                {
                    obj["$ref"] = existing;
                    return;
                }
                // The exporter can first encounter this type in a collection. Its strict
                // definition must stay intact, so materialize the first partial copy here.
                var definition = schema;
                foreach (var token in source[full.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries))
                    definition = definition[token.Replace("~1", "/").Replace("~0", "~")]!;
                obj.Remove("$ref");
                foreach (var (key, value) in definition.AsObject()) obj.TryAdd(key, value?.DeepClone());
            }
            copies[source] = target;
            if (obj["properties"] is not JsonObject fields) return;
            obj.Remove("required");
            foreach (var (name, field) in fields)
            {
                string path = "/properties/" + name.Replace("~", "~0").Replace("/", "~1");
                Visit(field, source + path, target + path);
            }
        }
    }
}
