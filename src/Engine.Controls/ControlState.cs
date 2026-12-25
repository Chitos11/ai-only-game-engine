namespace Engine.Controls;

/// <summary>The same binding requirements and conversion are used by the window and the CLI.</summary>
public sealed class InputProfile<T>(string file, string[] buttons, string[] axes, Func<ControlState, T> resolve)
    where T : struct
{
    public ControlState Load(string? alternateFile = null)
    {
        var bindings = InputBindings.Read(alternateFile ?? file);
        foreach (string name in buttons)
            if (!bindings.Buttons.ContainsKey(name))
                throw new InvalidDataException($"$.buttons.{name}: Missing required button.");
        foreach (string name in axes)
            if (!bindings.Axes.ContainsKey(name))
                throw new InvalidDataException($"$.axes.{name}: Missing required axis.");
        // Check names used by the conversion even when they were left out of the required lists.
        var state = new ControlState(bindings);
        Resolve(state);
        return state;
    }

    public T Resolve(ControlState state) => resolve(state);
}

/// <summary>Action transitions are sampled once per tick, after combining all devices.</summary>
public sealed class ControlState(InputBindings bindings)
{
    public InputBindings Bindings => bindings;
    private HashSet<string> _now = [], _before = [];
    private readonly Dictionary<string, float> _axes = [];

    public bool Down(string action) => bindings.Buttons.ContainsKey(action) ? _now.Contains(action)
        : throw new InvalidDataException($"$.buttons.{action}: Unknown button.");
    public bool Pressed(string action) => Down(action) && !_before.Contains(action);
    public bool Released(string action) => !Down(action) && _before.Contains(action);
    public float Axis(string action) => bindings.Axes.ContainsKey(action) ? _axes.GetValueOrDefault(action)
        : throw new InvalidDataException($"$.axes.{action}: Unknown axis.");
    public int Direction(string action) => Axis(action) switch { >= .5f => 1, <= -.5f => -1, _ => 0 };

    /// <param name="held">Keys and pad buttons currently down.</param>
    /// <param name="pressed">Keys pressed since the previous tick, including short taps.</param>
    /// <param name="sticks">Normalized, deadzone-adjusted values. Positive Y points down.</param>
    public void Update(IReadOnlySet<string> held, IReadOnlySet<string>? pressed = null,
        IReadOnlyDictionary<string, float>? sticks = null)
    {
        bool Active(string[] keys)
        {
            foreach (string key in keys)
                if (held.Contains(key) || pressed?.Contains(key) == true) return true;
            return false;
        }
        (_before, _now) = (_now, _before);
        _now.Clear();
        foreach (var (name, keys) in bindings.Buttons)
            if (Active(keys)) _now.Add(name);
        foreach (var (name, binding) in bindings.Axes)
        {
            int digital = (Active(binding.Positive) ? 1 : 0) - (Active(binding.Negative) ? 1 : 0);
            float value = digital;
            if (digital == 0 && binding.Stick != null && sticks != null)
                value = sticks.GetValueOrDefault(binding.Stick);
            if (!(value is >= -1 and <= 1)) throw new ArgumentException($"Invalid stick value for '{name}'.");
            _axes[name] = value;
        }
    }

    public void ClearEdges()
    {
        _before.Clear();
        _before.UnionWith(_now);
    }

    public void Reset()
    {
        _now.Clear();
        _before.Clear();
        _axes.Clear();
    }
}
