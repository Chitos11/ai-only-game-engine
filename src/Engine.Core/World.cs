namespace Engine.Core;

public delegate void ComponentAction<T>(Entity entity, ref T component) where T : notnull;
public delegate void ComponentAction<T, U>(Entity entity, ref T first, ref U second)
    where T : notnull where U : notnull;

public sealed class Entity
{
    private World? _world;

    internal Entity(World world, string id, long order) => (_world, Id, Order) = (world, id, order);
    /// <summary>Stable across snapshots, distinct even when an ID is reused.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long Order { get; }
    internal void Detach() => _world = null;
    public string Id { get; }

    public Entity Add<T>(T component) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(component);
        if (_world is null) throw new InvalidOperationException($"'{Id}' has been removed.");
        _world.Attach(this, component);
        return this;
    }

    public bool Has<T>() where T : notnull => _world?.Pool<T>()?.Has(this) == true;

    /// <summary>For structs this returns a copy. Use World.ForEach to mutate a stored value.</summary>
    public T Get<T>() where T : notnull =>
        _world?.Pool<T>() is { } pool ? pool.Get(this)
            : throw new KeyNotFoundException($"'{Id}' has no {typeof(T).Name}.");
}

/// <summary>Entity IDs are case-sensitive. Iteration always follows spawn order.</summary>
public sealed class World
{
    private readonly Dictionary<string, Entity> _byId = new(StringComparer.Ordinal);
    private readonly List<Entity> _ordered = [];
    private readonly Dictionary<Type, IComponentPool> _pools = [];
    private readonly Dictionary<Type, object> _resources = [];
    private int _queryDepth;
    internal long NextOrder { get; set; }
    internal IReadOnlyDictionary<Type, object> Resources => _resources;
    public IReadOnlyList<Entity> Entities { get; }
    /// <summary>Invalidate local indices when membership changes or a component reference is replaced.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public long StructureVersion { get; private set; }

    /// <summary>Raised after attachment, reference replacement or entity removal.
    /// Record the affected entity here and update derived indices between queries.</summary>
    public event Action<Entity>? ComponentsChanged;

    private void Invalidate(Entity entity)
    {
        StructureVersion++;
        ComponentsChanged?.Invoke(entity);
    }

    public World() => Entities = _ordered.AsReadOnly();

    // Only the selected resource values go through the snapshot contract. Entities and
    // unselected values remain untouched, even if the destination fails during setup.
    internal void CopyResourcesFrom(World source, Type[] types, ComponentRegistry registry)
    {
        var selected = new World();
        foreach (var type in types)
            if (source._resources.TryGetValue(type, out var value)) selected._resources.Add(type, value);
        if (selected._resources.Count == 0) return;
        var copies = registry.Restore(registry.Save(selected, 0)).World;
        foreach (var (type, value) in copies._resources) _resources[type] = value;
    }

    public void AddResource<T>(T value) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!_resources.TryAdd(typeof(T), value))
            throw new InvalidOperationException($"Resource '{typeof(T).Name}' already exists.");
    }

    public bool HasResource<T>() where T : notnull => _resources.ContainsKey(typeof(T));

    public T GetResource<T>() where T : notnull =>
        _resources.TryGetValue(typeof(T), out var value) ? (T)value
            : throw new KeyNotFoundException($"Missing resource '{typeof(T).Name}'.");

    public void SetResource<T>(T value) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!_resources.ContainsKey(typeof(T)))
            throw new KeyNotFoundException($"Missing resource '{typeof(T).Name}'.");
        _resources[typeof(T)] = value;
    }

    public Entity Spawn(string id)
    {
        EnsureMutable();
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var entity = new Entity(this, id, checked(NextOrder++));
        if (!_byId.TryAdd(id, entity))
            throw new ArgumentException($"Duplicate entity ID '{id}'.", nameof(id));
        _ordered.Add(entity);
        StructureVersion++;
        return entity;
    }

    public Entity Find(string id) =>
        _byId.TryGetValue(id, out var entity) ? entity
            : throw new KeyNotFoundException($"Unknown entity '{id}'.");

    public bool Remove(string id)
    {
        EnsureMutable();
        if (!_byId.Remove(id, out var entity)) return false;
        foreach (var pool in _pools.Values) pool.Remove(entity);
        _ordered.Remove(entity);
        entity.Detach();
        Invalidate(entity);
        return true;
    }

    internal ComponentPool<T>? Pool<T>() where T : notnull =>
        (ComponentPool<T>?)_pools.GetValueOrDefault(typeof(T));

    internal void Attach<T>(Entity entity, T value) where T : notnull
    {
        EnsureMutable();
        var pool = Pool<T>();
        if (pool is null) _pools.Add(typeof(T), pool = new ComponentPool<T>());
        pool.Add(entity, value);
        Invalidate(entity);
    }

    public IEnumerable<T> Components<T>() where T : notnull => Pool<T>()?.Items ?? [];

    internal IEnumerable<(Type Type, object Value)> Attached(Entity entity)
    {
        foreach (var (type, pool) in _pools)
            if (pool.Find(entity) is { } value)
                yield return (type, value);
    }

    /// <summary>View of one column, valid until the next structural change to the world.</summary>
    public ReadOnlySpan<T> Read<T>() where T : notnull =>
        Pool<T>() is { } pool ? pool.Values : ReadOnlySpan<T>.Empty;

    public void ForEach<T>(ComponentAction<T> visit) where T : notnull
    {
        ArgumentNullException.ThrowIfNull(visit);
        if (Pool<T>() is not { } pool) return;
        _queryDepth++;
        try
        {
            var values = pool.Values;
            var owners = pool.Owners;
            for (int i = 0; i < values.Length; i++)
            {
                var before = values[i];
                visit(owners[i], ref values[i]);
                if (!typeof(T).IsValueType && !ReferenceEquals(before, values[i])) Invalidate(owners[i]);
            }
        }
        finally { _queryDepth--; }
    }

    /// <summary>Merge two ordered columns without hashing or fetching unrelated entities.</summary>
    public void ForEach<T, U>(ComponentAction<T, U> visit) where T : notnull where U : notnull
    {
        ArgumentNullException.ThrowIfNull(visit);
        if (typeof(T) == typeof(U)) throw new ArgumentException("Query two distinct component types.");
        if (Pool<T>() is not { } first || Pool<U>() is not { } second) return;
        _queryDepth++;
        try
        {
            var a = first.Owners;
            var b = second.Owners;
            var av = first.Values;
            var bv = second.Values;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                if (a[i].Order < b[j].Order) { i++; continue; }
                if (a[i].Order > b[j].Order) { j++; continue; }
                var left = av[i];
                var right = bv[j];
                visit(a[i], ref av[i], ref bv[j]);
                if (!typeof(T).IsValueType && !ReferenceEquals(left, av[i]) ||
                    !typeof(U).IsValueType && !ReferenceEquals(right, bv[j])) Invalidate(a[i]);
                i++;
                j++;
            }
        }
        finally { _queryDepth--; }
    }

    internal void EnsureMutable()
    {
        if (_queryDepth != 0)
            throw new InvalidOperationException("Change world structure or restore state between queries.");
    }
}
