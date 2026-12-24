using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>The conditions at the beginning of the recorded round.</summary>
public sealed record ReplayMetadata(string EngineVersion, string GameVersion, string SceneHash, int TickRate,
    long? Seed = null)
{
    public static ReplayMetadata Capture<T>(Simulation<T> game, string sceneHash)
    {
        static string Version(Assembly assembly) =>
            (assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? assembly.GetName().Version!.ToString()).Split('+')[0];

        return new(Version(typeof(Simulation<>).Assembly), Version(game.GetType().Assembly), sceneHash,
            game.TickRate, game.World.HasResource<RandomStreams>() ? game.World.GetResource<RandomStreams>().Seed : null);
    }
}

/// <summary>Version 1 is a segment array. Version 2 also records the initial conditions.</summary>
public sealed record Replay<TInput>(Segment<TInput>[] Inputs, ReplayMetadata? Metadata = null) where TInput : struct
{
    private sealed record Document(int Format, string EngineVersion, string GameVersion, string SceneHash,
        int TickRate, [property: JsonPropertyOrder(1)] Segment<TInput>[] Inputs,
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
        try
        {
            using var json = ParseDocument(stream);
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
                return new Replay<TInput>(GameJson.FromElement<Segment<TInput>[]>(root)!).Validate();
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("Expected a replay array or a format 2 object.");
            var doc = GameJson.FromElement<Document>(root)!;
            if (doc.Format != 2) throw new InvalidDataException("Expected replay format 2.");
            if (doc.Seed == null && root.TryGetProperty("seed", out _))
                throw new InvalidDataException("Omit seed when the game has no engine.random resource.");
            var metadata = new ReplayMetadata(doc.EngineVersion, doc.GameVersion, doc.SceneHash, doc.TickRate, doc.Seed);
            return new Replay<TInput>(doc.Inputs, metadata).Validate();
        }
        catch (JsonException ex) { throw new InvalidDataException(ex.Message, ex); }
    }

    private static JsonDocument ParseDocument(Stream stream)
    {
        try { return JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false }); }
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
                Inputs, m.Seed));
        else
            GameJson.Write(stream, Inputs);
    }

    private Replay<TInput> Validate()
    {
        if (Inputs == null || Inputs.Any(s => s.Ticks <= 0))
            throw new InvalidDataException("Every replay segment must have positive ticks.");
        if (Metadata is not { } m) return this;
        if (string.IsNullOrWhiteSpace(m.EngineVersion) || string.IsNullOrWhiteSpace(m.GameVersion))
            throw new InvalidDataException("Expected engineVersion and gameVersion.");
        if (m.SceneHash is not { Length: 64 } || m.SceneHash.Any(c => !char.IsAsciiHexDigitLower(c)))
            throw new InvalidDataException("Expected sceneHash to be 64 lowercase hexadecimal characters.");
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
        fields["inputs"] = new JsonObject { ["$ref"] = "#/$defs/segments" };
        return new JsonObject
        {
            ["$schema"] = "https://json-schema.org/draft/2020-12/schema",
            ["$defs"] = new JsonObject { ["segments"] = segments },
            ["oneOf"] = new JsonArray(new JsonObject { ["$ref"] = "#/$defs/segments" }, document)
        };
    }
}
