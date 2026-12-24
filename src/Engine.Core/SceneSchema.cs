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
        var resources = new JsonObject();
        var versions = new JsonArray();
        foreach (var entry in SceneEntries)
        {
            types.Add(entry.Name, new JsonObject { ["type"] = "integer", ["const"] = entry.Version });
            var schema = SceneJson.GetJsonSchemaAsNode(entry.Type, SchemaOptions);
            string prefix = entry.Resource ? "#/properties/resources" :
                "#/properties/entities/items/properties/components";
            Rebase(schema, $"{prefix}/properties/{entry.Name}");
            (entry.Resource ? resources : components).Add(entry.Name, schema);

            // Missing versions mean 1. Require a version only when a newer type is actually used.
            if (entry.Version == 1) continue;
            var present = new JsonObject { ["required"] = new JsonArray(entry.Name) };
            var uses = entry.Resource ? With("resources", present) :
                With("entities", new JsonObject { ["contains"] = With("components", present) });
            versions.Add(new JsonObject
            {
                ["if"] = uses,
                ["then"] = With("types", new JsonObject { ["required"] = new JsonArray(entry.Name) })
            });
        }

        var entity = Closed(new JsonObject
        {
            ["id"] = new JsonObject { ["type"] = "string", ["pattern"] = @"\S" },
            ["components"] = Closed(components)
        }, "id", "components");
        var scene = Closed(new JsonObject
        {
            ["format"] = new JsonObject { ["type"] = "integer", ["const"] = 1 },
            ["types"] = Closed(types),
            ["resources"] = Closed(resources),
            ["entities"] = new JsonObject { ["type"] = "array", ["items"] = entity }
        }, "format", "resources", "entities");
        scene["$schema"] = "https://json-schema.org/draft/2020-12/schema";
        if (versions.Count > 0) scene["allOf"] = versions;
        return scene;

        static JsonObject Closed(JsonObject properties, params string[] required)
        {
            var result = new JsonObject
            {
                ["type"] = "object", ["properties"] = properties, ["additionalProperties"] = false
            };
            if (required.Length > 0) result["required"] = new JsonArray(required.Select(s => (JsonNode)s).ToArray());
            return result;
        }

        static JsonObject With(string name, JsonObject constraint) => new()
        {
            ["required"] = new JsonArray(name), ["properties"] = new JsonObject { [name] = constraint }
        };
    }

    private static void Rebase(JsonNode? node, string prefix)
    {
        if (node is JsonObject obj)
        {
            if (obj["$ref"] is JsonValue reference && reference.TryGetValue<string>(out var pointer) &&
                pointer.StartsWith('#'))
                obj["$ref"] = prefix + pointer[1..];
            foreach (var (_, child) in obj) Rebase(child, prefix);
        }
        else if (node is JsonArray array)
            foreach (var child in array) Rebase(child, prefix);
    }
}
