using System.Text.Json.Serialization;

namespace Engine.Core;

[method: JsonConstructor]
public readonly record struct StateValue(string Current, string? Previous = null, long EnteredTick = 0);

public enum TransitionReason { NoRule, TooEarly, Signal, Elapsed }

public readonly record struct Transition(string From, string To, TransitionReason Reason)
{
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
    public static StateRule Any(string signal, string to) => new(null, Name(signal), Name(to), 0);
    public static StateRule After(string from, long ticks, string to) => new(Name(from), null, Name(to), ticks);
    public static StateRule End(string state) => new(Name(state), null, null, 0);
}

/// <summary>Build once and share across entities. Only the StateValue goes in the world.</summary>
public sealed class StateRules
{
    private sealed class Node
    {
        public readonly Dictionary<string, string> Signals = new(StringComparer.Ordinal);
        public StateRule? Timeout;
        public bool Terminal;
    }

    private readonly string initial;
    private readonly Dictionary<string, Node> states = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> any = new(StringComparer.Ordinal);

    public StateRules(string initial, params StateRule[] rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(initial);
        ArgumentNullException.ThrowIfNull(rules);
        this.initial = initial;
        states.Add(initial, new());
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
            if (rule.To == null)
            {
                if (node.Terminal) throw new ArgumentException($"Duplicate end state '{rule.From}'.");
                node.Terminal = true;
            }
            else if (rule.Signal != null)
            {
                if (!node.Signals.TryAdd(rule.Signal, rule.To))
                    throw new ArgumentException($"Duplicate signal '{rule.Signal}' in '{rule.From}'.");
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
            foreach (string signal in node.Signals.Keys)
                if (any.ContainsKey(signal))
                    throw new ArgumentException($"Global signal '{signal}' overlaps a rule in '{name}'.");
            bool local = node.Timeout != null || node.Signals.Count != 0;
            if (node.Terminal && local) throw new ArgumentException($"End state '{name}' has an outgoing rule.");
            if (!node.Terminal && !local && any.Count == 0)
                throw new ArgumentException($"State '{name}' has no outgoing rule. Mark it as an end state.");
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(initial);
        if (!states[initial].Terminal)
            foreach (string target in any.Values) pending.Enqueue(target);
        while (pending.TryDequeue(out string? name))
        {
            if (!visited.Add(name)) continue;
            var node = states[name];
            foreach (string target in node.Signals.Values) pending.Enqueue(target);
            if (node.Timeout != null) pending.Enqueue(node.Timeout.To!);
        }
        foreach (string name in states.Keys)
            if (!visited.Contains(name)) throw new ArgumentException($"State '{name}' is unreachable from '{initial}'.");
    }

    public StateValue Start(long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        return new(initial, null, now);
    }

    private Node Lookup(string name) => name != null && states.TryGetValue(name, out var node)
        ? node : throw new InvalidOperationException($"Unknown saved state '{name ?? "<null>"}'.");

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
        if (!node.Terminal && signal != null &&
            (node.Signals.TryGetValue(signal, out to) || any.TryGetValue(signal, out to)))
            reason = TransitionReason.Signal;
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
