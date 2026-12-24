using System.Text.Json.Serialization;

namespace Engine.Core;

public sealed record SceneError(string Path, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Entity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Component = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Allowed = null);

public sealed class SceneLoadException : Exception
{
    internal SceneLoadException(int count, SceneError[] errors)
        : base($"{errors[0].Path}: {errors[0].Message} ({count} scene error(s))")
        => (ErrorCount, Errors) = (count, errors);

    public int ErrorCount { get; }
    public IReadOnlyList<SceneError> Errors { get; }
}

internal readonly record struct SceneLocation(string Path, string? Entity = null, string? Component = null)
{
    public SceneLocation Field(string name) => this with
    {
        Path = Path + (name.Length > 0 && (char.IsAsciiLetter(name[0]) || name[0] == '_') &&
            name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? "." + name : Key(name))
    };

    public SceneLocation Index(int index) => this with { Path = $"{Path}[{index}]" };
    public SceneLocation Named(string name) => new(Path + Key(name), Entity, name);

    private static string Key(string name) =>
        "['" + name.Replace("\\", "\\\\").Replace("'", "\\'") + "']";
}

/// <summary>Map game rule failures back to the original source order, even after deserialization.</summary>
public sealed class SceneValidation
{
    private const int Limit = 20;
    private readonly Dictionary<string, SceneLocation> _entities = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _positions = new(StringComparer.Ordinal);
    private readonly List<(int Order, SceneError Error)> _first = [];
    private int _next;
    internal int Count { get; private set; }

    internal SceneValidation() { }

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
        Add(location, message, order: _positions.GetValueOrDefault(location.Path, order));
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
        if (Count > 0) throw new SceneLoadException(Count, _first.Select(x => x.Error).ToArray());
    }
}
