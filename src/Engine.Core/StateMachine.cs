namespace Engine.Core;

/// <summary>One transition per step. The first matching input wins. State-local timers expire on exit.</summary>
public sealed class StateMachine<TState, TSignal>(TState initial)
    where TState : notnull where TSignal : notnull
{
    private readonly Dictionary<(TState, TSignal), TState> _transitions = [];
    private readonly Queue<TSignal> _pending = [];
    private readonly List<(long Due, TSignal Signal)> _timers = [];
    private bool _stepping;

    public TState State { get; private set; } = initial;
    public long Age { get; private set; }
    public event Action<TState, TState>? Changed;

    public void On(TState from, TSignal signal, TState to) => _transitions.Add((from, signal), to);
    public void Post(TSignal signal) => _pending.Enqueue(signal);

    public void After(int ticks, TSignal signal)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ticks);
        _timers.Add((checked(Age + ticks), signal));
    }

    public void Step()
    {
        if (_stepping) throw new InvalidOperationException("Post a signal instead of stepping recursively.");
        _stepping = true;
        try
        {
            Age++;
            // External signals have priority over timers due this tick.
            int keep = 0;
            for (int i = 0; i < _timers.Count; i++)
            {
                var timer = _timers[i];
                if (timer.Due <= Age) Post(timer.Signal);
                else _timers[keep++] = timer;
            }
            _timers.RemoveRange(keep, _timers.Count - keep);
            while (_pending.TryDequeue(out var signal))
            {
                if (!_transitions.TryGetValue((State, signal), out var next)) continue;
                var old = State;
                State = next;
                Age = 0;
                _timers.Clear();
                _pending.Clear();
                Changed?.Invoke(old, next);
                break;
            }
        }
        finally { _stepping = false; }
    }
}
