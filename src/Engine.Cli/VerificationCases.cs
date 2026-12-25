using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Cli;

internal sealed record VerificationSummary(JsonObject[] Results, int Failed, [property: JsonIgnore] int ExitCode)
{
    public bool Ok => Failed == 0;
    public int Count => Results.Length;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? IssueGuide => Ok ? null : IssueReport.Support;
}

/// <summary>Inline data is validated for the entire suite. File references are resolved only when executed.</summary>
internal sealed record VerificationCase<TInput>(string Name, Dictionary<string, string> Options,
    long? Seed, Segment<TInput>[]? Inputs, Checkpoint[]? InlineChecks, long[] Observe) where TInput : struct
{
    private const int MaxCases = 100;
    private const int MaxObservations = 20;

    private sealed record Definition(string Name, string? Replay = null, Segment<TInput>[]? Inputs = null,
        string? Scene = null, long? Seed = null, string? Entity = null, string? SceneMismatch = null,
        JsonElement Checks = default, long[]? Observe = null);

    private static JsonException Invalid(string field, string reason) => new(reason, "$." + field, null, null);

    public static VerificationCase<TInput>[] Read(string path, string? selected, bool seeded)
    {
        using var stream = File.OpenRead(path);
        string location = "$";
        try
        {
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() is < 1 or > MaxCases)
                throw new InvalidDataException($"Expected 1 to {MaxCases} cases.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            var cases = new List<VerificationCase<TInput>>();
            foreach (var item in root.EnumerateArray())
            {
                location = $"$[{cases.Count}]";
                var test = Parse(item, seeded);
                if (!names.Add(test.Name)) throw Invalid("name", $"Duplicate case name '{test.Name}'.");
                cases.Add(test);
            }
            if (selected == null) return cases.ToArray();
            var match = cases.Find(c => c.Name == selected);
            if (match != null) return [match];
            location = "$";
            throw new InvalidDataException($"Unknown case '{selected}'. Available names: {string.Join(", ", names)}.");
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            string suffix = ex is JsonException { Path: { } pointer } ? pointer.TrimStart('$') : "";
            throw new InvalidDataException($"{location}{suffix}: {ex.Message}", ex);
        }
    }

    private static VerificationCase<TInput> Parse(JsonElement item, bool seeded)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a case object.");
        foreach (var field in item.EnumerateObject())
            if (field.Value.ValueKind == JsonValueKind.Null ||
                field.Value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(field.Value.GetString()))
                throw Invalid(field.Name, "Value cannot be null or blank.");

        var value = GameJson.FromElement<Definition>(item)!;
        if ((value.Replay == null) == (value.Inputs == null))
            throw new InvalidDataException("Supply exactly one of replay or inputs.");
        if (value.Inputs is { } segments)
        {
            if (segments.Length == 0) throw Invalid("inputs", "Expected at least one segment.");
            for (int i = 0; i < segments.Length; i++)
                if (segments[i].Ticks <= 0)
                    throw Invalid($"inputs[{i}].ticks", "Segment length must be positive.");
        }
        if (value.Seed != null && (!seeded || value.Seed is < 0 or > RandomStreams.MaxSeed))
            throw Invalid("seed", $"Expected a seeded game and a value from 0 to {RandomStreams.MaxSeed}.");
        if (value.SceneMismatch != null && (value.SceneMismatch != "allow" || value.Replay == null))
            throw Invalid("sceneMismatch", "Expected 'allow' with a replay file.");

        var options = new Dictionary<string, string>();
        if (value.Scene != null) options.Add("--scene", value.Scene);
        if (value.Entity != null) options.Add("--entity", value.Entity);
        if (value.Replay != null) options.Add("--replay", value.Replay);
        if (value.SceneMismatch != null) options.Add("--scene-mismatch", value.SceneMismatch);

        Checkpoint[]? checks = null;
        switch (value.Checks.ValueKind)
        {
            case JsonValueKind.String:
                options.Add("--checks", value.Checks.GetString()!);
                break;
            case JsonValueKind.Array:
                try { checks = GameJson.FromElement<Checkpoint[]>(value.Checks)!; }
                catch (JsonException ex) { throw Invalid("checks" + ex.Path?.TrimStart('$'), ex.Message); }
                Checks.Validate(checks, "$.checks");
                break;
            case JsonValueKind.Undefined when value.Observe != null:
                break;
            default:
                throw new InvalidDataException("Supply checks (file or array), observe, or both.");
        }
        if (value.Observe is { } ticks)
        {
            if (ticks.Length is < 1 or > MaxObservations)
                throw Invalid("observe", $"Expected 1 to {MaxObservations} ticks.");
            for (int i = 0; i < ticks.Length; i++)
                if (ticks[i] < 0 || i > 0 && ticks[i] <= ticks[i - 1])
                    throw Invalid($"observe[{i}]", "Use non-negative, strictly increasing ticks.");
        }
        return new(value.Name, options, value.Seed, value.Inputs, checks, value.Observe ?? []);
    }

    public static JsonObject Schema(bool seeded)
    {
        JsonObject Text() => new() { ["type"] = "string", ["pattern"] = @"\S" };
        JsonObject Required(string key) => new() { ["required"] = new JsonArray(key) };
        var checks = GameJson.Schema(typeof(Checkpoint[]));
        checks["minItems"] = 1;
        checks["description"] = "Strictly increasing checkpoint ticks.";
        var check = checks["items"]!["properties"]!;
        check["tick"]!["minimum"] = 0;
        check["tick"]!["maximum"] = long.MaxValue;
        check["expect"] = new JsonObject { ["type"] = "object", ["minProperties"] = 1 };
        var fields = new JsonObject
        {
            ["name"] = Text(), ["scene"] = Text(), ["entity"] = Text(), ["replay"] = Text(),
            ["inputs"] = new JsonObject { ["$ref"] = "#/$defs/segments", ["minItems"] = 1 },
            ["sceneMismatch"] = new JsonObject { ["const"] = "allow" },
            ["checks"] = new JsonObject { ["oneOf"] = new JsonArray(Text(), checks) },
            ["observe"] = new JsonObject
            {
                ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxObservations,
                ["uniqueItems"] = true, ["description"] = "Strictly increasing observation ticks.",
                ["items"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = long.MaxValue }
            }
        };
        if (seeded) fields["seed"] = new JsonObject
            { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = RandomStreams.MaxSeed };
        return new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxCases,
            ["description"] = "Unique case names. Resolve paths from the working directory.",
            ["$defs"] = Replay<TInput>.Schema()["$defs"]!.DeepClone(),
            ["items"] = new JsonObject
            {
                ["type"] = "object", ["additionalProperties"] = false, ["properties"] = fields,
                ["required"] = new JsonArray("name"),
                ["oneOf"] = new JsonArray(Required("replay"), Required("inputs")),
                ["anyOf"] = new JsonArray(Required("checks"), Required("observe")),
                ["dependentRequired"] = new JsonObject { ["sceneMismatch"] = new JsonArray("replay") }
            }
        };
    }
}
