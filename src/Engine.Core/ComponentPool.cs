using System.Runtime.InteropServices;

namespace Engine.Core;

internal interface IComponentPool
{
    object? Find(Entity owner);
    void Remove(Entity owner);
}

/// <summary>One dense, spawn-ordered column per component type. Structs are stored inline.</summary>
internal sealed class ComponentPool<T> : IComponentPool where T : notnull
{
    private readonly List<Entity> _owners = [];
    private readonly List<T> _values = [];
    private readonly Dictionary<Entity, int> _indices = [];

    internal ReadOnlySpan<Entity> Owners => CollectionsMarshal.AsSpan(_owners);
    internal Span<T> Values => CollectionsMarshal.AsSpan(_values);
    internal IEnumerable<T> Items { get; }

    internal ComponentPool() => Items = _values.AsReadOnly();

    internal bool Has(Entity entity) => _indices.ContainsKey(entity);

    object? IComponentPool.Find(Entity owner) =>
        _indices.TryGetValue(owner, out int index) ? _values[index] : null;

    internal T Get(Entity entity) => _indices.TryGetValue(entity, out var index)
        ? _values[index] : throw new KeyNotFoundException($"'{entity.Id}' has no {typeof(T).Name}.");

    internal void Add(Entity entity, T component)
    {
        if (Has(entity))
            throw new InvalidOperationException($"'{entity.Id}' already has a {typeof(T).Name}.");

        // Normal spawn + attach is an append. Only late attachments move existing rows.
        int index = _owners.Count;
        while (index > 0 && _owners[index - 1].Order > entity.Order) index--;
        _owners.Insert(index, entity);
        _values.Insert(index, component);
        ReindexFrom(index);
    }

    public void Remove(Entity owner)
    {
        if (!_indices.Remove(owner, out int index)) return;
        _owners.RemoveAt(index);
        _values.RemoveAt(index);
        ReindexFrom(index);
    }

    private void ReindexFrom(int index)
    {
        for (; index < _owners.Count; index++) _indices[_owners[index]] = index;
    }
}
