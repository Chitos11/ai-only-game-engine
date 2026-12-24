namespace Engine.Core;

/// <summary>A factory supplies fresh components for each instance. Only the spawned entity is rolled back on failure.</summary>
public sealed class Prefab(Action<Entity> build)
{
    public Entity Spawn(World world, string id)
    {
        var instance = world.Spawn(id);
        try { build(instance); }
        catch { world.Remove(id); throw; }
        return instance;
    }
}

public sealed class Scene
{
    private readonly Stack<IDisposable> _owned = new();
    public string Id { get; }
    public World World { get; } = new();
    public bool Unloaded { get; private set; }
    internal Scene(string id) => Id = id;

    public T Own<T>(T resource) where T : class, IDisposable
    {
        ObjectDisposedException.ThrowIf(Unloaded, this);
        ArgumentNullException.ThrowIfNull(resource);
        _owned.Push(resource);
        return resource;
    }

    internal void Release(List<Exception> failures)
    {
        Unloaded = true;
        while (_owned.TryPop(out var resource))
        {
            try { resource.Dispose(); }
            catch (Exception e) { failures.Add(e); }
        }
    }
}

/// <summary>Load and unload on the simulation thread between steps. The last loaded scene is active.</summary>
public sealed class SceneSet : IDisposable
{
    private readonly List<Scene> _loaded = [];
    private bool _changing, _disposed;
    public World Persistent { get; } = new();
    public IReadOnlyList<Scene> Loaded { get; }
    public Scene? Active => _loaded.Count == 0 ? null : _loaded[^1];

    public SceneSet() => Loaded = _loaded.AsReadOnly();

    public Scene Load(string id, Action<Scene> populate, bool additive = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(populate);
        EnsureIdle();
        if (additive && _loaded.Exists(s => s.Id == id)) throw new ArgumentException($"Already loaded: {id}");
        _changing = true;
        try
        {
            var next = new Scene(id);
            try { populate(next); }
            catch (Exception error)
            {
                var errors = new List<Exception> { error };
                next.Release(errors);
                if (errors.Count > 1) throw new AggregateException(errors);
                throw;
            }
            var previous = additive ? [] : _loaded.ToArray();
            if (!additive) _loaded.Clear();
            _loaded.Add(next);
            Release(previous);
            return next;
        }
        finally { _changing = false; }
    }

    public bool Unload(string id)
    {
        EnsureIdle();
        int index = _loaded.FindIndex(s => s.Id == id);
        if (index < 0) return false;
        var scene = _loaded[index];
        _loaded.RemoveAt(index);
        _changing = true;
        try { Release([scene]); }
        finally { _changing = false; }
        return true;
    }

    private static void Release(Scene[] scenes)
    {
        if (scenes.Length == 0) return;
        List<Exception> errors = [];
        for (int i = scenes.Length - 1; i >= 0; i--) scenes[i].Release(errors);
        if (errors.Count > 0) throw new AggregateException("Scene cleanup failed after unloading.", errors);
    }

    private void EnsureIdle()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_changing) throw new InvalidOperationException("A scene transition is already in progress.");
    }

    public void Dispose()
    {
        if (_disposed) return;
        EnsureIdle();
        _disposed = true;
        var previous = _loaded.ToArray();
        _loaded.Clear();
        Release(previous);
    }
}
