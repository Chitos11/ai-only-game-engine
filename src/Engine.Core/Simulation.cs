using System.Security.Cryptography;

namespace Engine.Core;

/// <summary>Tick is the number of completed updates. Input for tick zero advances to tick one.</summary>
public abstract partial class Simulation<TInput>
{
    private static readonly object FailureKey = new();
    private int _updateDepth;
    private bool _restoring;
    private string? _sceneSource;

    /// <summary>One-based input tick of a failed update, including after a game restart.</summary>
    public static long? FailedTick(Exception error) => error.Data[FailureKey] as long?;

    protected Simulation(int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        TickRate = tickRate;
    }

    public World World { get; private set; } = new();
    public ComponentRegistry Components { get; } = new();
    public int TickRate { get; }
    public long Tick { get; private set; }
    public float DeltaSeconds => 1f / TickRate;
    public virtual bool Finished => false;

    public void Step(TInput input)
    {
        if (_restoring) throw new InvalidOperationException("Cannot step while restoring a snapshot.");
        if (Finished) return;
        if (Scenes != null && _updateDepth != 0) throw new InvalidOperationException("Nested scene update.");
        _updateDepth++;
        try
        {
            Update(input);
            if (_requested != null) Enter(_requested, Tick + 1);
            else Tick++;
        }
        catch (Exception error) when (error is not OutOfMemoryException && !error.Data.IsReadOnly)
        {
            // Preserve the exception type and stack for callers outside the CLI, too.
            error.Data[FailureKey] = Tick + 1;
            throw;
        }
        finally
        {
            _requested = null;
            _updateDepth--;
        }
    }

    /// <summary>Initialize an empty simulation from a registered scene. Only publish a validated world.</summary>
    protected void LoadScene(string json, Action<World, SceneValidation>? validate = null)
    {
        EnsureBetweenTicks();
        if (Tick != 0 || World.NextOrder != 0 || World.Resources.Count != 0)
            throw new InvalidOperationException("Load a scene into a new, empty world.");
        World = Components.CreateWorldFromScene(json, (world, errors) =>
        {
            _references = errors.References;
            AssetReferences = errors.AssetReferences ?? [];
            validate?.Invoke(world, errors);
        });
        _sceneSource = json;
    }

    /// <summary>Inspect the common scene at startup, before stepping or restoring the game.</summary>
    public SceneInspection InspectScene(string? entityId = null)
    {
        if (_sceneSource == null) throw new InvalidDataException("This game does not load a common scene.");
        if (Tick != 0) throw new InvalidOperationException("Inspect the scene at startup.");
        return Components.InspectScene(Scene == null ? _sceneSource : Scenes!.Sources[Scene], entityId);
    }

    /// <summary>Capture a complete tick as deterministic UTF-8 JSON. The caller owns the bytes.</summary>
    public byte[] SaveSnapshot()
    {
        EnsureBetweenTicks();
        return Components.Save(World, Tick, Scene, SceneStartTick);
    }

    public static string HashSnapshot(ReadOnlySpan<byte> snapshot) =>
        Convert.ToHexStringLower(SHA256.HashData(snapshot));

    public string StateHash() => HashSnapshot(SaveSnapshot());

    /// <summary>Replace the world and clock of a game constructed from the same scene.</summary>
    public void RestoreSnapshot(ReadOnlySpan<byte> snapshot)
    {
        EnsureBetweenTicks();
        _restoring = true;
        try
        {
            var previous = (World, Tick, Scene, SceneStartTick);
            (World, Tick, Scene, SceneStartTick) = Components.Restore(snapshot, Scenes);
            try { OnRestored(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                (World, Tick, Scene, SceneStartTick) = previous;
                OnRestored();
                throw new InvalidDataException($"Cannot reconnect restored world: {ex.Message}", ex);
            }
        }
        finally { _restoring = false; }
    }

    private void EnsureBetweenTicks()
    {
        if (_updateDepth != 0 || _restoring)
            throw new InvalidOperationException("Save or restore snapshots between ticks.");
        World.EnsureMutable();
    }

    /// <summary>Rebind cached references only. Also called after rollback if rebinding failed.</summary>
    protected virtual void OnRestored() { }

    protected abstract void Update(TInput input);
}

/// <summary>Optional pipeline for games that split a tick into ordered systems.</summary>
public abstract class SystemSimulation<TInput>(int tickRate) : Simulation<TInput>(tickRate)
{
    private readonly List<Action<TInput>> _systems = [];
    private bool _started;

    protected void AddSystem(Action<TInput> system)
    {
        ArgumentNullException.ThrowIfNull(system);
        if (_started) throw new InvalidOperationException("Register systems before the first tick.");
        _systems.Add(system);
    }

    protected sealed override void Update(TInput input)
    {
        _started = true;
        foreach (var system in _systems)
        {
            system(input);
            if (Finished) break;
        }
    }
}

/// <summary>Convert elapsed wall time to whole simulation steps without rounding each frame.</summary>
public sealed class FixedStepClock
{
    private readonly int _tickRate;
    private long _remainder;

    public FixedStepClock(int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        _tickRate = tickRate;
    }

    /// <summary>Residual part of a tick for optional display interpolation.</summary>
    public double Fraction => _remainder / (double)TimeSpan.TicksPerSecond;

    /// <summary>Maximum elapsed time consumed by one interactive frame.</summary>
    public static TimeSpan MaxFrameTime { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>Bound catch-up after a host stall. Offline stepping uses Advance directly.</summary>
    public int AdvanceFrame(TimeSpan elapsed) =>
        Advance(elapsed > MaxFrameTime ? MaxFrameTime : elapsed);

    public int Advance(TimeSpan elapsed)
    {
        if (elapsed < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(elapsed));
        long scaled = checked(elapsed.Ticks * _tickRate + _remainder);
        int steps = checked((int)(scaled / TimeSpan.TicksPerSecond));
        _remainder = scaled % TimeSpan.TicksPerSecond;
        return steps;
    }

    public void Reset() => _remainder = 0;
}
