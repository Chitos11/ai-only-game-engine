namespace Engine.Core;

public abstract partial class Simulation<TInput>
{
    private HashSet<(SceneLocation Location, string Target)>? _references;
    private IReadOnlyDictionary<string, byte[]>? _initial;
    private Type[] _carry = [];
    private string? _requested;

    public IReadOnlyList<AssetUse> AssetReferences { get; private set; } = [];
    public SceneList? Scenes { get; private set; }
    public string? Scene { get; private set; }
    public string? StartScene { get; private set; }
    public long SceneStartTick { get; private set; }
    public IReadOnlyDictionary<string, SceneSummary>? SceneSummaries { get; private set; }
    public IReadOnlyList<string>? UnreachableScenes { get; private set; }

    /// <summary>Registered resource names to retain. Random streams always carry over.</summary>
    protected virtual IEnumerable<string> CarryResources => [];

    /// <summary>Initialize visit-specific state after resource carry and before OnRestored.</summary>
    protected virtual void PrepareScene() { }

    /// <summary>Load and validate every scene with the game's normal text loader. Retain only
    /// the selected game and independent, reusable snapshots of the fresh worlds.</summary>
    public static TGame FromScenes<TGame>(SceneList scenes, Func<string, TGame> load, string? start = null)
        where TGame : Simulation<TInput>
    {
        string selected = scenes.Select(start);
        var summaries = new Dictionary<string, SceneSummary>(StringComparer.Ordinal);
        var initial = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var errors = new List<SceneError>();
        var uses = new List<AssetUse>();
        int count = 0;
        int? tickRate = null;
        TGame? game = null;
        foreach (var (name, json) in scenes.Sources)
        {
            try
            {
                TGame item = load(json);
                if (item.Tick != 0 || item.Scenes != null || item._sceneSource == null)
                    throw SceneList.Error("$", "Load each scene with LoadScene on a fresh game.", name);
                tickRate ??= item.TickRate;
                if (tickRate != item.TickRate) throw SceneList.Error("$", "All scenes must use the same tick rate.", name);
                foreach (var use in item.AssetReferences) uses.Add(use with { Scene = name });
                HashSet<string> targets = new(StringComparer.Ordinal);
                foreach (var (at, target) in item._references ?? [])
                {
                    if (!scenes.Sources.ContainsKey(target))
                    {
                        count++;
                        if (errors.Count < 20)
                            errors.Add(new(at.Path, $"Unknown scene '{target}'.", at.Entity, at.Component,
                                scenes.Sources.Keys.ToArray(), name));
                    }
                    else targets.Add(target);
                }
                summaries[name] = new(item.World.Entities.Count, scenes.Hashes[name],
                    targets.Order(StringComparer.Ordinal).ToArray());
                initial[name] = item.SaveSnapshot();
                if (name == selected) game = item;
            }
            catch (SceneLoadException ex)
            {
                foreach (var use in ex.AssetReferences) uses.Add(use with { Scene = name });
                count += ex.ErrorCount;
                errors.AddRange(ex.Errors.Take(20 - errors.Count).Select(e => e with { Scene = name }));
            }
            catch (InvalidDataException ex)
            {
                count++;
                if (errors.Count < 20) errors.Add(new("$", ex.Message, Scene: name));
            }
        }
        if (count > 0) throw new SceneLoadException(count, errors.ToArray()) { AssetReferences = uses };

        var reached = new HashSet<string>(StringComparer.Ordinal) { selected };
        Queue<string> queue = new();
        queue.Enqueue(selected);
        while (queue.TryDequeue(out string? name))
            foreach (string target in summaries[name].References)
                if (reached.Add(target)) queue.Enqueue(target);

        game!.AssetReferences = uses;
        game.Scenes = scenes;
        game.SceneSummaries = summaries;
        game.UnreachableScenes = summaries.Keys.Except(reached).Order(StringComparer.Ordinal).ToArray();
        game.StartScene = selected;
        game._carry = game.CarryResources.Select(game.Components.ResourceType).Append(typeof(RandomStreams)).Distinct().ToArray();
        game._initial = initial;
        game.Enter(selected, 0);
        return game;
    }

    /// <summary>Return false for an ordinary scene so its original restart path can run.</summary>
    public bool RestartScenes()
    {
        if (StartScene == null) return false;
        EnsureBetweenTicks();
        Enter(StartScene, 0);
        return true;
    }

    protected void RequestScene(string name)
    {
        if (_updateDepth == 0 || _restoring || _initial == null)
            throw new InvalidOperationException("Request a scene during an update of a scene list.");
        if (name == null || !_initial.ContainsKey(name))
            throw new InvalidOperationException($"Unknown scene '{name}'. Choose from {string.Join(", ", _initial.Keys)}.");
        if (_requested != null && _requested != name)
            throw new InvalidOperationException($"Conflicting scene requests '{_requested}' and '{name}'.");
        _requested = name;
    }

    private void Enter(string name, long tick)
    {
        var next = Components.Restore(_initial![name]).World;
        if (tick != 0) next.CopyResourcesFrom(World, _carry, Components);
        var previous = (World, Tick, Scene, SceneStartTick);
        (World, Tick, Scene, SceneStartTick) = (next, tick, name, tick);
        _restoring = true;
        try
        {
            PrepareScene();
            OnRestored();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            (World, Tick, Scene, SceneStartTick) = previous;
            if (Scene != null) OnRestored();
            throw;
        }
        finally { _restoring = false; }
    }
}
