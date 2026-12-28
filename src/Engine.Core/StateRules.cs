using System.Text.Json.Serialization;

namespace Engine.Core;

[method: JsonConstructor]
public readonly record struct StateValue(string Current, string? Previous = null, long EnteredTick = 0)
{
    // Empty names are reserved for default structs. Keep their zeroed storage on round-trip.
    public string Current { get => field ?? ""; init; } = Current == "" ? null! : Current;
}

public enum TransitionReason { NoRule, TooEarly, Signal, Elapsed, Ignored }

[method: JsonConstructor]
public readonly record struct Transition(string From, string To, TransitionReason Reason)
{
    public string From { get => field ?? ""; init; } = From == "" ? null! : From;
    public string To { get => field ?? ""; init; } = To == "" ? null! : To;

    // A self-transition also exits and re-enters the state.
    [JsonIgnore] public bool Changed => Reason is TransitionReason.Signal or TransitionReason.Elapsed;
}

/// <summary>Definitions used only to build a StateRules table.</summary>
public sealed class StateRule
{
    internal string? From { get; }
    internal string? Signal { get; }
    internal string? To { get; }
    internal long Delay { get; }

    private StateRule(string? from, string? signal, string? to, long delay) =>
        (From, Signal, To, Delay) = (from, signal, to, delay);

    private static string Name(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return name;
    }

    public static StateRule On(string from, string signal, string to) => new(Name(from), Name(signal), Name(to), 0);
    public static StateRule Ignore(string from, string signal) => new(Name(from), Name(signal), null, 0);
    public static StateRule Any(string signal, string to) => new(null, Name(signal), Name(to), 0);
    public static StateRule After(string from, long ticks, string to) => new(Name(from), null, Name(to), ticks);
    public static StateRule End(string state) => new(Name(state), null, null, 0);
}

/// <summary>Build once and share across entities. Only the StateValue goes in the world.</summary>
public sealed class StateRules
{
    private sealed class Node
    {
        // A null destination explicitly consumes the signal without leaving this state.
        public readonly Dictionary<string, string?> Signals = new(StringComparer.Ordinal);
        public StateRule? Timeout;
        public bool Terminal;

        public IEnumerable<string> Targets()
        {
            foreach (var target in Signals.Values)
                if (target != null) yield return target;
            if (Timeout != null) yield return Timeout.To!;
        }
    }

    private readonly string initial;
    private readonly Dictionary<string, Node> states = new(StringComparer.Ordinal);

    public StateRules(string initial, params StateRule[] rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initial);
        ArgumentNullException.ThrowIfNull(rules);
        this.initial = initial;
        states.Add(initial, new());
        var any = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            ArgumentNullException.ThrowIfNull(rule);
            if (rule.To != null) states.TryAdd(rule.To, new());
            if (rule.From == null)
            {
                if (!any.TryAdd(rule.Signal!, rule.To!))
                    throw new ArgumentException($"Duplicate global signal '{rule.Signal}' for '{any[rule.Signal!]}' and '{rule.To}'.");
                continue;
            }

            states.TryAdd(rule.From, new());
            var node = states[rule.From];
            if (rule.Signal != null)
            {
                if (!node.Signals.TryAdd(rule.Signal, rule.To))
                    throw new ArgumentException($"Duplicate signal '{rule.Signal}' in '{rule.From}'.");
            }
            else if (rule.To == null)
            {
                if (node.Terminal) throw new ArgumentException($"Duplicate end state '{rule.From}'.");
                node.Terminal = true;
            }
            else
            {
                if (rule.Delay <= 0) throw new ArgumentException($"Expected a positive delay in '{rule.From}'.");
                if (node.Timeout != null) throw new ArgumentException($"Duplicate timeout in '{rule.From}'.");
                node.Timeout = rule;
            }
        }

        foreach (var (name, node) in states)
        {
            if (node.Terminal)
            {
                if (node.Timeout != null || node.Signals.Count != 0)
                    throw new ArgumentException($"End state '{name}' has an outgoing rule.");
                continue;
            }

            // Resolve priorities once. Validation and Step must see the same transitions.
            foreach (var (signal, target) in any) node.Signals.TryAdd(signal, target);
            if (!node.Targets().Any(target => target != name))
                throw new ArgumentException($"State '{name}' has no exit to another state. Mark it as an end state.");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(initial);
        while (pending.TryDequeue(out string? name))
        {
            if (!visited.Add(name)) continue;
            foreach (string target in states[name].Targets()) pending.Enqueue(target);
        }
        foreach (string name in states.Keys)
            if (!visited.Contains(name)) throw new ArgumentException($"State '{name}' is unreachable from '{initial}'.");
    }

    public StateValue Start(long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        return new(initial, null, now);
    }

    private Node Lookup(string name) => states.TryGetValue(name, out var node)
        ? node : throw new InvalidOperationException(name.Length == 0
            ? "Initialize the state with StateRules.Start before stepping it." : $"Unknown saved state '{name}'.");

    /// <summary>Take at most one transition. A matching signal wins over a due timeout.</summary>
    public Transition Step(ref StateValue state, long now, string? signal = null)
    {
        string from = state.Current;
        var node = Lookup(from);
        if (state.Previous != null) Lookup(state.Previous);
        ArgumentOutOfRangeException.ThrowIfNegative(state.EnteredTick);
        ArgumentOutOfRangeException.ThrowIfLessThan(now, state.EnteredTick);
        string? to;
        TransitionReason reason;
        if (signal != null && node.Signals.TryGetValue(signal, out to))
        {
            if (to == null) return new(from, from, TransitionReason.Ignored);
            reason = TransitionReason.Signal;
        }
        else if (node.Timeout != null && now - state.EnteredTick >= node.Timeout.Delay)
        {
            to = node.Timeout.To!;
            reason = TransitionReason.Elapsed;
        }
        else
            return new(from, from, signal == null && node.Timeout != null
                ? TransitionReason.TooEarly : TransitionReason.NoRule);

        state = new(to, from, now);
        return new(from, to, reason);
    }
}
