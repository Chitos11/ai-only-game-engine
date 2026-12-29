using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>The conditions at the beginning of the recorded round.</summary>
public sealed record ReplayMetadata(string EngineVersion, string GameVersion, string SceneHash, int TickRate,
    long? Seed = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartScene { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, string>? SceneHashes { get; init; }

    public static ReplayMetadata Capture<T>(Simulation<T> game, string sceneHash)
    {
        static string Version(Assembly assembly) =>
            (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version!.ToString()).Split('+')[0];

        return new(Version(typeof(Simulation<>).Assembly), Version(game.GetType().Assembly), game.Scenes?.Hash ?? sceneHash,
            game.TickRate, game.World.HasResource<RandomStreams>() ? game.World.GetResource<RandomStreams>().Seed : null)
        {
            StartScene = game.StartScene, SceneHashes = game.Scenes?.Hashes
        };
    }
}

/// <summary>Version 1 is a segment array. Version 2 also records the initial conditions.</summary>
public sealed record Replay<TInput>(Segment<TInput>[] Inputs, ReplayMetadata? Metadata = null) where TInput : struct
{
    private sealed record Document(int Format, string EngineVersion, string GameVersion, string SceneHash,
        int TickRate,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? StartScene = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyDictionary<string, string>? SceneHashes = null,
        [property: JsonPropertyOrder(1), JsonRequired] Segment<TInput>[] Inputs = null!,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? Seed = null);

    public int Format => Metadata == null ? 1 : 2;

    public static Replay<TInput> Read(string path)
    {
        using var stream = File.OpenRead(path);
        return Read(stream);
    }

    /// <summary>Read a complete JSON document, leaving the caller's stream open.</summary>
    public static Replay<TInput> Read(Stream stream)
    {
        using var json = ParseDocument(stream);
        var root = json.RootElement;
        try
        {
            if (root.ValueKind == JsonValueKind.Array)
                return new Replay<TInput>(GameJson.FromElement<Segment<TInput>[]>(root)!).Validate();
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected a replay array or a format 2 object.");
            var doc = GameJson.FromElement<Document>(root)!;
            if (doc.Format != 2) throw new InvalidDataException("Expected replay format 2.");
            if (doc.Seed == null && root.TryGetProperty("seed", out _))
                throw new InvalidDataException("Omit seed when the game has no engine.random resource.");
            if (doc.StartScene == null && root.TryGetProperty("startScene", out _) ||
                doc.SceneHashes == null && root.TryGetProperty("sceneHashes", out _))
                throw new InvalidDataException("Omit startScene and sceneHashes for a single scene.");
            var metadata = new ReplayMetadata(doc.EngineVersion, doc.GameVersion, doc.SceneHash, doc.TickRate, doc.Seed)
            {
                StartScene = doc.StartScene, SceneHashes = doc.SceneHashes
            };
            return new Replay<TInput>(doc.Inputs, metadata).Validate();
        }
        catch (JsonException ex) { throw Explain(root, ex); }
    }

    private static string Field(string array, int index, string field, string reason) =>
        $"Replay segment {index + 1} at {array}[{index}]{field}: {reason}";

    // Keep the serializer as the authority for accepted inputs. Add context only on failure.
    private static InvalidDataException Explain(JsonElement root, JsonException error)
    {
        string prefix = root.ValueKind == JsonValueKind.Array ? "$" : "$.inputs";
        string path = error.Path ?? "";
        int end = path.IndexOf(']');
        if (!path.StartsWith(prefix + "[", StringComparison.Ordinal) || end <= prefix.Length + 1 ||
            !int.TryParse(path.AsSpan(prefix.Length + 1, end - prefix.Length - 1), out int index))
            return new($"Invalid replay field at {error.Path ?? "$"}. See describe replay.", error);

        var item = (prefix == "$" ? root : root.GetProperty("inputs"))[index];
        InvalidDataException Invalid(string field, string reason) => new(Field(prefix, index, field, reason), error);
        if (item.ValueKind != JsonValueKind.Object) return Invalid("", "Expected an object with ticks and input.");
        foreach (var key in item.EnumerateObject())
            if (key.Name is not ("ticks" or "input"))
                return Invalid("." + key.Name, "Unknown field. Use ticks and input.");
        if (!item.TryGetProperty("ticks", out var ticks) || ticks.ValueKind != JsonValueKind.Number ||
            !ticks.TryGetInt32(out int count) || count <= 0)
            return Invalid(".ticks", "Expected a positive integer up to 2147483647.");
        if (!item.TryGetProperty("input", out _)) return Invalid(".input", "Provide the input for this segment.");
        string suffix = path[(end + 1)..];
        return Invalid(suffix.Length == 0 ? ".input" : suffix, "Expected a value matching the game's input schema. See describe input.");
    }

    private static JsonDocument ParseDocument(Stream stream)
    {
        try { return JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
        catch (JsonException ex) { throw new InvalidDataException(ex.Message, ex); }
        // Checking duplicate property names unescapes them before deserialization. An unmatched
        // surrogate here throws InvalidOperationException instead of JsonException.
        catch (InvalidOperationException ex) { throw new InvalidDataException(ex.Message, ex); }
    }

    /// <summary>Write UTF-8 JSON, leaving the caller's stream open.</summary>
    public void Write(Stream stream)
    {
        Validate();
        if (Metadata is { } m)
            GameJson.Write(stream, new Document(Format, m.EngineVersion, m.GameVersion, m.SceneHash, m.TickRate,
                m.StartScene, m.SceneHashes, Inputs, m.Seed));
        else
            GameJson.Write(stream, Inputs);
    }

    private Replay<TInput> Validate()
    {
        if (Inputs == null) throw new InvalidDataException("Expected an inputs array.");
        for (int i = 0; i < Inputs.Length; i++)
            if (Inputs[i].Ticks <= 0)
                throw new InvalidDataException(Field(Metadata == null ? "$" : "$.inputs", i, ".ticks",
                    "Expected a positive integer up to 2147483647."));
        if (Metadata is not { } m) return this;
        if (string.IsNullOrWhiteSpace(m.EngineVersion) || string.IsNullOrWhiteSpace(m.GameVersion))
            throw new InvalidDataException("Expected engineVersion and gameVersion.");
        if (m.SceneHash is not { Length: 64 } || m.SceneHash.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new InvalidDataException("Expected sceneHash to be 64 lowercase hexadecimal characters.");
        if (m.SceneHashes == null ? m.StartScene != null :
            string.IsNullOrWhiteSpace(m.StartScene) || !m.SceneHashes.ContainsKey(m.StartScene) ||
            m.SceneHashes.Any(p => string.IsNullOrWhiteSpace(p.Key) || p.Value is not { Length: 64 } ||
                p.Value.Any(c => !char.IsAsciiHexDigitLower(c))))
            throw new InvalidDataException("Expected startScene and a hash for each named scene.");
        if (m.TickRate <= 0) throw new InvalidDataException("Expected a positive tickRate.");
        if (m.Seed is < 0 or > RandomStreams.MaxSeed)
            throw new InvalidDataException($"Expected seed from 0 to {RandomStreams.MaxSeed}.");
        return this;
    }

    /// <summary>Standalone JSON Schema for both versions and the game's actual input type.</summary>
    public static JsonObject Schema()
    {
        var segments = GameJson.Schema(typeof(Segment<TInput>[]));
        var ticks = segments["items"]!["properties"]!["ticks"]!;
        ticks["minimum"] = 1;
        ticks["maximum"] = int.MaxValue;
        GameJson.Rebase(segments, "#/$defs/segments");
        var document = GameJson.Schema(typeof(Document));
        var fields = document["properties"]!;
        fields["format"]!["const"] = 2;
        fields["engineVersion"]!["pattern"] = @"\S";
        fields["gameVersion"]!["pattern"] = @"\S";
        fields["sceneHash"]!["pattern"] = "^[0-9a-f]{64}$";
        fields["tickRate"]!["minimum"] = 1;
        fields["tickRate"]!["maximum"] = int.MaxValue;
        fields["seed"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = RandomStreams.MaxSeed };
        fields["startScene"] = new JsonObject { ["type"] = "string", ["pattern"] = @"\S" };
        fields["sceneHashes"] = new JsonObject
        {
            ["type"] = "object", ["minProperties"] = 1,
            ["additionalProperties"] = new JsonObject { ["type"] = "string", ["pattern"] = "^[0-9a-f]{64}$" }
        };
        document["dependentRequired"] = new JsonObject
        {
            ["startScene"] = new JsonArray("sceneHashes"), ["sceneHashes"] = new JsonArray("startScene")
        };
        fields["inputs"] = new JsonObject { ["$ref"] = "#/$defs/segments" };
        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$defs"] = new JsonObject { ["segments"] = segments },
            ["oneOf"] = new JsonArray(new JsonObject { ["$ref"] = "#/$defs/segments" }, document)
        };
    }
}
