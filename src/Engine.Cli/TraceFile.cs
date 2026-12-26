using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Engine.Core;

namespace Engine.Cli;

internal sealed record TraceHeader(int Format, string EngineVersion, string GameVersion, string SceneHash,
    int TickRate, long? Seed, TraceSelection Selection);

internal sealed record TraceFrame(long Tick, string Hash, IReadOnlyList<InspectedEntity> Entities,
    IReadOnlyDictionary<string, JsonElement> Resources,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Input = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scene = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SceneStartTick = null);

internal sealed record TraceEnd(long Tick, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Exception = null);

/// <summary>A single pass over either a trace file or a running simulation. Read through EOF to validate End.</summary>
internal abstract class TraceSource(TraceHeader header)
{
    public TraceHeader Header { get; } = header;
    public TraceEnd End { get; protected set; } = null!;
    public abstract IEnumerable<TraceFrame> Frames();
}

internal sealed class TraceFile : TraceSource, IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly StreamReader _reader;
    private TraceFile(StreamReader reader, TraceHeader header) : base(header) => _reader = reader;
    public void Dispose() => _reader.Dispose();

    public static TraceFile Open(string path)
    {
        var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
        try
        {
            var header = ReadLine(reader).Deserialize<TraceHeader>(Json)!;
            if (header.Format != 1 || string.IsNullOrWhiteSpace(header.EngineVersion) ||
                string.IsNullOrWhiteSpace(header.GameVersion) || !ValidHash(header.SceneHash) ||
                header.TickRate <= 0 || header.Seed is < 0 or > RandomStreams.MaxSeed)
                throw new InvalidDataException("Invalid trace header.");
            header.Selection.Validate();
            return new(reader, header);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    private static bool ValidHash(string text) => text.Length == 64 && text.All(char.IsAsciiHexDigitLower);

    private static JsonElement ReadLine(StreamReader reader)
    {
        string line = reader.ReadLine() ?? throw new InvalidDataException("Incomplete trace. Expected an end line.");
        try
        {
            var root = JsonElement.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected a trace object.");
            // JsonElement defers unescaping. Reject unmatched surrogates even after the first difference.
            if (line.Contains("\\u", StringComparison.Ordinal)) ValidateStrings(root);
            return root;
        }
        catch (InvalidOperationException ex) { throw new InvalidDataException("Invalid trace JSON.", ex); }
    }

    private static void ValidateStrings(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.String) _ = value.GetString();
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) ValidateStrings(item);
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var member in value.EnumerateObject()) ValidateStrings(member.Value);
    }

    private static bool ValidNames(IReadOnlyDictionary<string, JsonElement> values) =>
        values.Keys.All(name => Regex.IsMatch(name, @"\A[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*\z"));

    public override IEnumerable<TraceFrame> Frames()
    {
        var selection = Header.Selection;
        long? last = null;
        bool finalOnly = false;
        while (true)
        {
            var root = ReadLine(_reader);
            if (root.TryGetProperty("reason", out _))
            {
                End = root.Deserialize<TraceEnd>(Json)!;
                bool valid = End.Reason switch
                {
                    "range" => last == End.Tick && End.Tick == selection.To && End.Exception == null,
                    "finished" => last == End.Tick && End.Exception == null,
                    "exception" => !string.IsNullOrWhiteSpace(End.Exception) &&
                        (last == null ? End.Tick <= selection.From : End.Tick - 1 == last),
                    _ => false
                };
                if (!valid || End.Tick < 0 || End.Tick > selection.To || _reader.ReadLine() != null)
                    throw new InvalidDataException("Invalid trace ending or trailing data.");
                yield break;
            }

            var frame = root.Deserialize<TraceFrame>(Json)!;
            if (frame.Scene == null ? root.TryGetProperty("scene", out _) || root.TryGetProperty("sceneStartTick", out _) :
                string.IsNullOrWhiteSpace(frame.Scene) || frame.SceneStartTick is null or < 0 || frame.SceneStartTick > frame.Tick)
                throw new InvalidDataException($"Invalid scene at tick {frame.Tick}.");
            if (finalOnly || frame.Tick < 0 || frame.Tick > selection.To ||
                (last == null ? frame.Tick > selection.From : frame.Tick <= last || frame.Tick - last > selection.Every))
                throw new InvalidDataException($"Unexpected trace tick {frame.Tick}.");
            // A game may finish before --from or between samples. Only the last row can be off cadence.
            finalOnly = last == null ? frame.Tick != selection.From : frame.Tick - last != selection.Every;
            last = frame.Tick;
            if (!ValidHash(frame.Hash) || (frame.Tick == 0 ? root.TryGetProperty("input", out _) : frame.Input == null))
                throw new InvalidDataException($"Invalid hash or input at tick {frame.Tick}.");
            if (!ValidNames(frame.Resources) ||
                selection.Entity != null && selection.Fields.Length == 0 && frame.Resources.Count != 0)
                throw new InvalidDataException($"Invalid resources at tick {frame.Tick}.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entity in frame.Entities)
                if (entity == null || string.IsNullOrWhiteSpace(entity.Id) || !ids.Add(entity.Id) ||
                    !ValidNames(entity.Components) || (selection.Entity != null && selection.Entity != entity.Id))
                    throw new InvalidDataException($"Invalid entity at tick {frame.Tick}.");
            yield return frame;
        }
    }
}
