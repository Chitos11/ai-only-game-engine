using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>One effective reference, with its source location and the entity using it.</summary>
public sealed record AssetUse(string Kind, string Name, string Path, string? Entity, string? Component,
    string? Prefab, string? Scene = null);

public sealed record SceneError(string Path, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Entity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Component = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Allowed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scene = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Kind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? AllowedCount { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Prefab { get; init; }
}

public sealed class SceneLoadException : Exception
{
    public SceneLoadException(int count, SceneError[] errors)
        : base($"{errors[0].Path}: {errors[0].Message} ({count} scene error(s))")
        => (ErrorCount, Errors) = (count, errors);

    public int ErrorCount { get; }
    public IReadOnlyList<SceneError> Errors { get; }
    public IReadOnlyList<AssetUse> AssetReferences { get; internal init; } = [];
}

internal readonly record struct SceneLocation(string Path, string? Entity = null, string? Component = null, string? Prefab = null)
{
    public SceneLocation Field(string name) => this with
    {
        Path = Path + (name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? "." + name : Key(name))
    };

    public SceneLocation Index(int index) => this with { Path = $"{Path}[{index}]" };
    public SceneLocation Named(string name) => new(Path + Key(name), Entity, name, Prefab);

    private static string Key(string name) =>
        "['" + name.Replace("\\", "\\\\").Replace("'", "\\'") + "']";
}

/// <summary>Map game rule failures back to the original source order, even after deserialization.</summary>
public sealed class SceneValidation
{
    private const int Limit = 20;
    private readonly Dictionary<string, SceneLocation> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _positions = new(StringComparer.Ordinal);
    private Dictionary<string, SceneLocation>? _origins;
    private HashSet<(string Path, string Message)>? _reported;
    private readonly List<(int Order, SceneError Error)> _first = [];
    private int _next;
    internal int Count { get; private set; }

    internal SceneValidation() { }

    internal HashSet<(SceneLocation Location, string Target)>? References { get; private set; }

    internal List<AssetUse>? AssetReferences { get; private set; }

    internal void Reference(SceneLocation at, string target, string kind)
    {
        var (source, _) = Origin(at);
        if (kind == "scene") (References ??= []).Add((source, target));
        (AssetReferences ??= []).Add(new(kind, target, source.Path, at.Entity, source.Component, source.Prefab));
    }

    /// <summary>Some input could not be installed. Check available values without inferring missing ones.</summary>
    public bool HasInputErrors { get; internal set; }

    public void EntityError(string id, string? component, string message, string? field = null)
    {
        var at = _entities[id].Field("components");
        Rule(component == null ? at : at.Named(component), message, field);
    }

    public void ResourceError(string name, string message, string? field = null) =>
        Rule(new SceneLocation("$.resources").Named(name), message, field);

    public void EntitiesError(string message) => Add(new("$.entities"), message, order: _next);

    private void Rule(SceneLocation location, string message, string? field)
    {
        int order = _positions.GetValueOrDefault(location.Path, _next);
        if (field != null) location = location with { Path = location.Path + "." + field };
        SuppliedError(location, message, _positions.GetValueOrDefault(location.Path, order));
    }

    internal void SetOrigin(SceneLocation target, SceneLocation source) =>
        (_origins ??= new(StringComparer.Ordinal))[target.Path] = source;

    private (SceneLocation Location, int? Order) Origin(SceneLocation location)
    {
        if (_origins != null && location.Entity != null)
        {
            string path = location.Path;
            for (int end = path.Length; end > 0; end = path.LastIndexOfAny(['.', '['], end - 1))
            {
                if (!_origins.TryGetValue(path[..end], out var source)) continue;
                if (source.Entity != null) break;
                location = source with { Path = source.Path + path[end..] };
                return (location, _positions.GetValueOrDefault(location.Path, _positions.GetValueOrDefault(source.Path, _next)));
            }
        }
        return (location, null);
    }

    // Only supplied values and game rules use provenance. Required members and constructor
    // failures are properties of the completed entity, even if a definition supplied every field.
    internal void SuppliedError(SceneLocation location, string message, int? order = null)
    {
        var (source, position) = Origin(location);
        if (position != null && !(_reported ??= []).Add((source.Path, message))) return;
        Add(source, message, order: position ?? order);
    }

    internal void Mark(SceneLocation location) => _positions.TryAdd(location.Path, _next++);
    internal bool RegisterEntity(SceneLocation location) => _entities.TryAdd(location.Entity!, location);

    internal void Add(SceneLocation location, string message, IReadOnlyList<string>? allowed = null, int? order = null)
    {
        Count++;
        int index = order ?? _next++;
        int slot = _first.FindIndex(item => item.Order > index);
        if (slot < 0) slot = _first.Count;
        if (slot >= Limit) return;
        _first.Insert(slot, (index, new(location.Path, message, location.Entity, location.Component, allowed)));
        if (_first.Count > Limit) _first.RemoveAt(Limit);
    }

    internal void ThrowIfInvalid()
    {
        if (Count > 0) throw new SceneLoadException(Count, _first.Select(x => x.Error).ToArray())
        {
            AssetReferences = AssetReferences ?? []
        };
    }
}
