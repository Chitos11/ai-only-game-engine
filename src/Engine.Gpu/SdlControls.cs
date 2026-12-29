using Engine.Controls;
using static SDL3.SDL;

namespace Engine.Gpu;

internal enum WindowAction { None, Fullscreen, Close }

internal sealed class SdlControls(ControlState state)
{
    internal static readonly Dictionary<Keycode, string> Keys = Map();
    static Dictionary<Keycode, string> Map()
    {
        Dictionary<Keycode, string> map = new()
        {
            [Keycode.Left] = "Left", [Keycode.Right] = "Right", [Keycode.Up] = "Up", [Keycode.Down] = "Down",
            [Keycode.Space] = "Space", [Keycode.Return] = "Enter", [Keycode.KpEnter] = "Enter",
            [Keycode.Escape] = "Escape", [Keycode.Tab] = "Tab", [Keycode.Backspace] = "Backspace",
            [Keycode.LShift] = "Shift", [Keycode.RShift] = "Shift", [Keycode.LCtrl] = "Control",
            [Keycode.RCtrl] = "Control", [Keycode.LAlt] = "Alt", [Keycode.RAlt] = "Alt"
        };
        // Keycodes follow the layout. Some IMEs report the corresponding two-set jamo.
        const string korean = "ㅁㅠㅊㅇㄷㄹㅎㅗㅑㅓㅏㅣㅡㅜㅐㅔㅂㄱㄴㅅㅕㅍㅈㅌㅛㅋ";
        for (int i = 0; i < 26; i++)
        {
            string name = ((char)('A' + i)).ToString();
            map[Keycode.A + (uint)i] = map[(Keycode)korean[i]] = map[(Keycode)('A' + i)] = name;
        }
        for (int i = 0; i < 10; i++) map[Keycode.Alpha0 + (uint)i] = i.ToString();
        for (int i = 0; i < 12; i++) map[Keycode.F1 + (uint)i] = $"F{i + 1}";
        return map;
    }

    internal static readonly (GamepadButton Code, string Name)[] Buttons =
    [
        (GamepadButton.South, "Pad.A"), (GamepadButton.East, "Pad.B"),
        (GamepadButton.West, "Pad.X"), (GamepadButton.North, "Pad.Y"),
        (GamepadButton.Back, "Pad.Back"), (GamepadButton.Start, "Pad.Start"),
        (GamepadButton.LeftStick, "Pad.LeftStick"), (GamepadButton.RightStick, "Pad.RightStick"),
        (GamepadButton.LeftShoulder, "Pad.LeftShoulder"), (GamepadButton.RightShoulder, "Pad.RightShoulder"),
        (GamepadButton.DPadUp, "Pad.Up"), (GamepadButton.DPadDown, "Pad.Down"),
        (GamepadButton.DPadLeft, "Pad.Left"), (GamepadButton.DPadRight, "Pad.Right")
    ];

    readonly HashSet<string> held = [], taps = [], combined = [];
    readonly Dictionary<string, float> sticks = [];
    public ControlState State => state;

    // Keep pad transitions intact. A key already held when the editor opens must
    // become neutral, including when the editor closes in the same event pump.
    readonly HashSet<Keycode> captured = [];

    public void ReleaseKeyboard()
    {
        held.Clear();
        taps.RemoveWhere(static name => !name.StartsWith("Pad.", StringComparison.Ordinal));
    }

    public bool Capture(KeyboardEvent key, bool editing)
    {
        if (key.Type == EventType.KeyUp) return captured.Remove(key.Key);
        if (key.Key is Keycode.Return or Keycode.KpEnter or Keycode.F4 && (key.Mod & Keymod.Alt) != 0)
            return false;
        if (editing) captured.Add(key.Key);
        return editing || captured.Contains(key.Key);
    }

    public WindowAction Key(KeyboardEvent key)
    {
        if (!Keys.TryGetValue(key.Key, out string? name)) return WindowAction.None;
        if (key.Type == EventType.KeyUp) held.Remove(name);
        else if (!key.Repeat)
        {
            if (name is "Enter" or "F4" && ((key.Mod & Keymod.Alt) != 0 || held.Contains("Alt")))
            {
                held.Remove("Alt");
                taps.Remove("Alt");
                held.Remove(name);
                taps.Remove(name);
                return name == "Enter" ? WindowAction.Fullscreen : WindowAction.Close;
            }
            if (held.Add(name)) taps.Add(name);
        }
        return WindowAction.None;
    }

    public void Reset()
    {
        held.Clear();
        taps.Clear();
        captured.Clear();
        combined.Clear();
        state.Reset();
    }

    static void ReadButtons(nint pad, HashSet<string> destination)
    {
        foreach (var (code, name) in Buttons)
            if (GetGamepadButton(pad, code)) destination.Add(name);
    }

    // Keyboard taps already wait for Update. Retain buttons released before the next tick too.
    public void BufferButtons(nint pad)
    {
        if (pad == 0) return;
        // Don't extend a button held at the previous tick through a subsequent release.
        foreach (var (code, name) in Buttons)
            if (!combined.Contains(name) && GetGamepadButton(pad, code)) taps.Add(name);
    }

    public void Update(nint pad)
    {
        combined.Clear();
        combined.UnionWith(held);
        sticks.Clear();
        if (pad != 0)
        {
            ReadButtons(pad, combined);
            var left = StickInput.Normalize(GetGamepadAxis(pad, GamepadAxis.LeftX),
                GetGamepadAxis(pad, GamepadAxis.LeftY), StickInput.LeftDeadZone);
            var right = StickInput.Normalize(GetGamepadAxis(pad, GamepadAxis.RightX),
                GetGamepadAxis(pad, GamepadAxis.RightY), StickInput.RightDeadZone);
            sticks["Pad.LeftX"] = left.X;
            sticks["Pad.LeftY"] = left.Y;
            sticks["Pad.RightX"] = right.X;
            sticks["Pad.RightY"] = right.Y;
        }
        state.Update(combined, taps, sticks);
        taps.Clear();
    }
}

internal sealed class Gamepads : IDisposable
{
    readonly List<uint> ids = [];
    readonly bool active;
    public nint Current { get; private set; }

    public Gamepads(Action<string> warn)
    {
        active = InitSubSystem(InitFlags.Gamepad);
        if (!active) warn("Gamepad input unavailable. Keyboard input is still enabled.");
        else foreach (var id in GetGamepads(out _) ?? []) Connect(id);
    }

    public void Connect(uint id)
    {
        if (!active || ids.Contains(id)) return;
        ids.Add(id);
        Select();
    }

    public void Disconnect(uint id)
    {
        if (!ids.Remove(id) || Current == 0 || GetGamepadID(Current) != id) return;
        CloseGamepad(Current);
        Current = 0;
        Select();
    }

    void Select()
    {
        if (Current != 0) return;
        foreach (uint id in ids)
            if ((Current = OpenGamepad(id)) != 0) return;
    }

    public void Dispose()
    {
        if (Current != 0) CloseGamepad(Current);
        if (active) QuitSubSystem(InitFlags.Gamepad);
    }
}
