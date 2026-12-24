namespace Engine.Core;

public sealed class Entity
{
    private readonly Dictionary<Type, object> _components = [];

    internal Entity(string id) => Id = id;
    public string Id { get; }

    public Entity Add<T>(T component) where T : class
    {
        ArgumentNullException.ThrowIfNull(component);
        if (!_components.TryAdd(typeof(T), component))
            throw new InvalidOperationException($"'{Id}' already has a {typeof(T).Name}.");
        return this;
    }

    public bool Has<T>() where T : class => _components.ContainsKey(typeof(T));

    public T Get<T>() where T : class =>
        _components.TryGetValue(typeof(T), out var value) ? (T)value
            : throw new KeyNotFoundException($"'{Id}' has no {typeof(T).Name}.");
}

/// <summary>Entity IDs are case-sensitive. Iteration always follows spawn order.</summary>
public sealed class World
{
    private readonly Dictionary<string, Entity> _byId = new(StringComparer.Ordinal);
    private readonly List<Entity> _ordered = [];
    public IReadOnlyList<Entity> Entities { get; }

    public World() => Entities = _ordered.AsReadOnly();

    public Entity Spawn(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var entity = new Entity(id);
        if (!_byId.TryAdd(id, entity))
            throw new ArgumentException($"Duplicate entity ID '{id}'.", nameof(id));
        _ordered.Add(entity);
        return entity;
    }

    public Entity Find(string id) =>
        _byId.TryGetValue(id, out var entity) ? entity
            : throw new KeyNotFoundException($"Unknown entity '{id}'.");

    public bool Remove(string id) =>
        _byId.Remove(id, out var entity) && _ordered.Remove(entity);

    public IEnumerable<T> Components<T>() where T : class
    {
        foreach (var entity in _ordered)
            if (entity.Has<T>())
                yield return entity.Get<T>();
    }
}
