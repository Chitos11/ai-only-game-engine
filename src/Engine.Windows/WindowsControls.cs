using System.Collections.Frozen;
using Engine.Controls;

namespace Engine.Windows;

/// <summary>Translate host codes at the edge of the window. The game sees portable action names.</summary>
public sealed class WindowsControls(ControlState state)
{
    public static IReadOnlyDictionary<string, Keys> Keyboard { get; } = MapKeyboard();
    public static IReadOnlyDictionary<string, PadButton> PadButtons { get; } =
        Enum.GetValues<PadButton>().Where(b => b != PadButton.None).ToFrozenDictionary(b => "Pad." + b);
    private static readonly FrozenDictionary<Keys, string> Names = Keyboard.ToFrozenDictionary(p => p.Value, p => p.Key);

    private static FrozenDictionary<string, Keys> MapKeyboard()
    {
        Dictionary<string, Keys> map = new()
        {
            ["Left"] = Keys.Left, ["Right"] = Keys.Right, ["Up"] = Keys.Up, ["Down"] = Keys.Down,
            ["Space"] = Keys.Space, ["Enter"] = Keys.Enter, ["Escape"] = Keys.Escape,
            ["Tab"] = Keys.Tab, ["Backspace"] = Keys.Back, ["Shift"] = Keys.ShiftKey,
            ["Control"] = Keys.ControlKey, ["Alt"] = Keys.Menu
        };
        for (int i = 0; i < 26; i++) map.Add(((char)('A' + i)).ToString(), Keys.A + i);
        for (int i = 0; i < 10; i++) map.Add(((char)('0' + i)).ToString(), Keys.D0 + i);
        for (int i = 0; i < 12; i++) map.Add($"F{i + 1}", Keys.F1 + i);
        return map.ToFrozenDictionary();
    }

    public ControlState State => state;
    private readonly HashSet<string> _held = [], _pressed = [];
    private readonly Dictionary<string, float> _sticks = [];
    private long _nextPadProbe;

    internal static bool Supports(Keys keyData) => Names.ContainsKey(keyData & Keys.KeyCode);

    internal void Poll(IReadOnlySet<Keys> held, IReadOnlySet<Keys> pressed, long nowMs, Func<PadState> readPad)
    {
        // Retry an empty XInput slot on the host's monotonic clock. Keep sampling keys every tick.
        PadState pad = default;
        if (nowMs >= _nextPadProbe)
        {
            pad = readPad();
            _nextPadProbe = pad.Connected ? 0 : nowMs + 2_000;
        }
        Update(held, pressed, pad);
    }

    public void Update(IReadOnlySet<Keys> held, IReadOnlySet<Keys> pressed, PadState pad)
    {
        _held.Clear();
        _pressed.Clear();
        _sticks.Clear();
        foreach (var key in held)
            if (Names.TryGetValue(key, out var name)) _held.Add(name);
        foreach (var key in pressed)
            if (Names.TryGetValue(key, out var name)) _pressed.Add(name);
        if (pad.Connected)
        {
            foreach (var (name, button) in PadButtons)
                if ((pad.Buttons & button) != 0) _held.Add(name);
            _sticks["Pad.LeftX"] = pad.Left.X;
            _sticks["Pad.LeftY"] = pad.Left.Y;
            _sticks["Pad.RightX"] = pad.Right.X;
            _sticks["Pad.RightY"] = pad.Right.Y;
        }
        state.Update(_held, _pressed, _sticks);
    }
}
