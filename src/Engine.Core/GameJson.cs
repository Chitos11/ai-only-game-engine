using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using System.Text.Json.Serialization;

namespace Engine.Core;

public static class GameJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static T Read<T>(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options)
            ?? throw new InvalidDataException($"Empty value in '{path}'.");
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    internal static void Write<T>(Stream stream, T value) => JsonSerializer.Serialize(stream, value, Options);
    internal static JsonSerializerOptions CopyOptions() => new(Options);

    /// <summary>Read a nested value using the same strict rules as a standalone game document.</summary>
    public static T? FromElement<T>(JsonElement value) => value.Deserialize<T>(Options);

    public static JsonElement ToElement<T>(T value) => JsonSerializer.SerializeToElement(value, Options);

    public static JsonNode Schema(Type type) => Options.GetJsonSchemaAsNode(type,
        new JsonSchemaExporterOptions { TreatNullObliviousAsNonNullable = true });

    internal static void Rebase(JsonNode? node, string prefix)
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
