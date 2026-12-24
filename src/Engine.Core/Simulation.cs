namespace Engine.Core;

/// <summary>Tick is the number of completed updates. Input for tick zero advances to tick one.</summary>
public abstract class Simulation<TInput>
{
    private static readonly object FailureKey = new();

    /// <summary>One-based input tick of a failed update, including after a game restart.</summary>
    public static long? FailedTick(Exception error) => error.Data[FailureKey] as long?;

    protected Simulation(int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        TickRate = tickRate;
    }

    public World World { get; } = new();
    public ComponentRegistry Components { get; } = new();
    public int TickRate { get; }
    public long Tick { get; private set; }
    public float DeltaSeconds => 1f / TickRate;
    public virtual bool Finished => false;

    public void Step(TInput input)
    {
        if (Finished) return;
        try { Update(input); }
        catch (Exception error) when (error is not OutOfMemoryException && !error.Data.IsReadOnly)
        {
            // Preserve the exception type and stack for callers outside the CLI, too.
            error.Data[FailureKey] = Tick + 1;
            throw;
        }
        Tick++;
    }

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
