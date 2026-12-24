using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Engine.Core;

namespace Engine.Cli;

internal sealed record TraceSelection(long From, long To, long Every, string? Entity, string[] Fields)
{
    public bool IsFiltered() => Entity != null || Fields.Length != 0;

    public static TraceSelection Parse(Dictionary<string, string> options, long replayLength)
    {
        long Number(string key, long fallback)
        {
            if (!options.TryGetValue(key, out var text)) return fallback;
            if (long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value)) return value;
            throw new ArgumentException($"{key} must be a non-negative integer.");
        }

        var fields = options.TryGetValue("--fields", out var paths)
            ? paths.Split(',', StringSplitOptions.TrimEntries).Distinct().Order(StringComparer.Ordinal).ToArray()
            : [];
        var selection = new TraceSelection(Number("--from", 0), Number("--to", replayLength),
            Number("--every", 1), options.GetValueOrDefault("--entity"), fields);
        selection.Validate();
        return selection;
    }

    public void Validate()
    {
        if (From < 0 || To < From || Every < 1)
            throw new InvalidDataException("Expected 0 <= --from <= --to and --every >= 1.");
        if (Entity != null && string.IsNullOrWhiteSpace(Entity))
            throw new InvalidDataException("Expected a non-empty entity ID.");
        if (Fields.Any(string.IsNullOrWhiteSpace) || Fields.Distinct().Count() != Fields.Length)
            throw new InvalidDataException("Expected distinct, non-empty field paths.");
        foreach (string field in Fields) TraceFilter.ParsePath(field);
    }
}

/// <summary>Resolve against actual values so dynamic dictionary keys and transient components work.</summary>
internal sealed class TraceFilter
{
    private readonly TraceSelection _selection;
    private readonly Dictionary<string, List<(string Path, string[] Parts)>> _fields = [];
    private readonly HashSet<string> _missing = [];
    private bool _foundEntity;

    internal static (string Name, string[] Parts) ParsePath(string path)
    {
        var match = Regex.Match(path, @"\A([a-z][a-z0-9_]*\.[a-z][a-z0-9_]*)((?:\.[^\s.,\[\]]+|\[(?:0|[1-9][0-9]*)\])*)\z");
        if (!match.Success) throw new InvalidDataException($"Invalid field path '{path}'. Use name.type.field[0].member.");
        var parts = Regex.Matches(match.Groups[2].Value, @"\.[^.\[]+|\[[0-9]+\]").Select(m => m.Value).ToArray();
        if (parts.Any(p => p[0] == '[' && !int.TryParse(p.AsSpan(1, p.Length - 2), out _)))
            throw new InvalidDataException($"Invalid array index in '{path}'.");
        return (match.Groups[1].Value, parts);
    }

    public TraceFilter(TraceSelection selection, ComponentRegistry registry)
    {
        _selection = selection;
        if (selection.Fields.Length == 0) return;
        var names = registry.Describe().Concat(registry.DescribeResources()).Select(d => d.Name)
            .Order(StringComparer.Ordinal).ToArray();
        foreach (string path in selection.Fields)
        {
            var (name, parts) = ParsePath(path);
            if (!names.Contains(name))
                throw new InvalidDataException($"Unknown registration '{name}'. Available: {string.Join(", ", names)}.");
            if (!_fields.TryGetValue(name, out var list)) _fields.Add(name, list = []);
            list.Add((path, parts));
            _missing.Add(path);
        }
    }

    public void CheckResult(ReplayDiagnostics diagnostics)
    {
        if (_selection.Entity != null && !_foundEntity)
            throw new InvalidDataException($"Entity '{_selection.Entity}' never appeared in the selected range.");
        foreach (string path in _missing.Order(StringComparer.Ordinal))
            diagnostics.Warn("fields", $"Field '{path}' never appeared in the selected range.");
    }

    public TraceFrame Select(long tick, JsonElement? input, string hash, ComponentInspection state)
    {
        if (!_selection.IsFiltered()) return new(tick, hash, state.Entities, state.Resources, input);
        var entities = new List<InspectedEntity>();
        foreach (var entity in state.Entities)
        {
            if (_selection.Entity != null && entity.Id != _selection.Entity) continue;
            if (tick >= _selection.From) _foundEntity = true;
            var components = _fields.Count == 0 ? entity.Components : SelectValues(entity.Components);
            if (components.Count > 0 || _selection.Entity != null)
                entities.Add(new(entity.Id, components));
        }
        return new(tick, hash, entities, SelectValues(state.Resources), input);
    }

    private Dictionary<string, JsonElement> SelectValues(IReadOnlyDictionary<string, JsonElement> values)
    {
        var result = new Dictionary<string, JsonElement>();
        foreach (var (name, value) in values)
        {
            if (!_fields.TryGetValue(name, out var fields)) continue;
            JsonNode? selected = null;
            bool matched = false;
            foreach (var (path, parts) in fields)
            {
                if (!TryGet(value, parts, out var leaf)) continue;
                _missing.Remove(path);
                matched = true;
                selected = Insert(selected, parts, leaf);
            }
            if (matched) result.Add(name, GameJson.ToElement(selected));
        }
        return result;
    }

    private static bool TryGet(JsonElement value, string[] parts, out JsonElement leaf)
    {
        leaf = value;
        foreach (string part in parts)
        {
            if (part[0] == '.')
            {
                if (leaf.ValueKind != JsonValueKind.Object || !leaf.TryGetProperty(part[1..], out leaf)) return false;
            }
            else
            {
                int index = Index(part);
                if (leaf.ValueKind != JsonValueKind.Array || index >= leaf.GetArrayLength()) return false;
                leaf = leaf[index];
            }
        }
        return true;
    }

    private static int Index(string part) => int.Parse(part.AsSpan(1, part.Length - 2), CultureInfo.InvariantCulture);

    // Retain array indices. Never allocate for an index that wasn't present in the source.
    private static JsonNode? Insert(JsonNode? node, ReadOnlySpan<string> parts, JsonElement value)
    {
        if (parts.Length == 0) return JsonNode.Parse(value.GetRawText());
        string part = parts[0];
        if (part[0] == '.')
        {
            var obj = node?.AsObject() ?? new JsonObject();
            string name = part[1..];
            obj[name] = Insert(obj[name], parts[1..], value);
            return obj;
        }
        var array = node?.AsArray() ?? new JsonArray();
        int index = Index(part);
        while (array.Count <= index) array.Add(null);
        array[index] = Insert(array[index], parts[1..], value);
        return array;
    }
}
