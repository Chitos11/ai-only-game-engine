using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Cli;
using Engine.Controls;
using Engine.Gpu;
using static SDL3.SDL;
#if WINDOWS
using Engine.Windows;
#endif

internal static partial class WindowProbe
{
    // Exercise the real SDL window and joystick without any changes to the game's code.
    public static void Drive()
    {
        var size = new System.Drawing.Size(640, 400);
        using var surface = new WindowSurface("Drive", size, false, Console.WriteLine);
        using var pads = new Gamepads(Console.WriteLine);
        var window = surface.Handle;
        var failures = new List<string>();
        Require(SetWindowMinimumSize(window, 500, 300), "set minimum window size");
        var resize = new WindowDrive(1, [new(0), new(0, Resize: new(320, 200))]);
        using (var drive = new SdlDrive(resize, () => default, window, size, () => null))
        {
            drive.Begin(0);
            try
            {
                drive.Begin(0);
                failures.Add("Silently accepted a size smaller than the window minimum");
            }
            catch (InvalidDataException e)
            {
                GetWindowSize(window, out int w, out int h);
                Require((w, h) != (320, 200) && e.Message.Contains("step 2") &&
                    e.Message.Contains("320x200") && e.Message.Contains($"{w}x{h}"), e.Message);
            }
        }

        // Remove real OS focus without sending a scripted focus change.
        Require(HideWindow(window) && SyncWindow(window), "hide driven window");
        PumpEvents();
        Require(GetKeyboardFocus() == 0, "expected no SDL keyboard focus");
        const string hint = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS";
        var before = GetHint(hint);
        var pad = new WindowDrive(1, [new(1, Down: ["Pad.A"]), new(1, Focus: false)]);
        using (var drive = new SdlDrive(pad, () => default, window, size, () => null))
        {
            drive.Begin(0);
            if (!GetGamepadButton(drive.Pad, GamepadButton.South))
                failures.Add("Lost a virtual pad press without OS focus");
            drive.Begin(1);
            Require(drive.Ticks == 0 && !GetGamepadButton(drive.Pad, GamepadButton.South), "scripted focus loss");
        }
        Require(GetHint(hint) == before, "drive leaked a gamepad hint");
        Require(failures.Count == 0, string.Join(", ", failures));
        Console.WriteLine("Drive focus and resize passed");
    }

    static void Controls()
    {
        string path = Path.GetTempFileName();
        InputBindings bindings;
        try
        {
            var buttons = ControlNames.Keyboard.Concat(ControlNames.PadButtons).ToDictionary(k => k, k => new[] { k });
            buttons["either"] = ["A", "D"];
            var axes = ControlNames.Sticks.ToDictionary(s => s, s => new { negative = new[] { "Left" },
                positive = new[] { "Right" }, stick = s });
            File.WriteAllText(path, JsonSerializer.Serialize(new { format = 1, buttons, axes }));
            bindings = InputBindings.Read(path);
        }
        finally { File.Delete(path); }

        var input = new SdlControls(new(bindings));
        Require(ControlNames.Keyboard.ToHashSet().SetEquals(SdlControls.Keys.Values), "key inventory");
#if WINDOWS
        var desktop = new WindowsControls(new(bindings));
        HashSet<Keys> held = [], pressed = [];
#endif
        void Key(Keycode key, string name, bool down)
        {
            input.Key(new() { Key = key, Scancode = Scancode.Z, Type = down ? EventType.KeyDown : EventType.KeyUp });
#if WINDOWS
            var code = WindowsControls.Keyboard[name];
            if (!down) held.Remove(code);
            else if (held.Add(code)) pressed.Add(code);
#endif
        }

        void Tick(nint pad = 0, string? button = null, short x = 0, short y = 0)
        {
            input.Update(pad);
            Vector2 Expected(int deadzone)
            {
                var raw = new Vector2(x, y);
                float length = raw.Length();
                return length <= deadzone ? Vector2.Zero :
                    raw / length * Math.Min(1, (length - deadzone) / (short.MaxValue - deadzone));
            }
            var left = Expected(7849);
            var right = Expected(8689);
#if WINDOWS
            desktop.Update(held, pressed, new PadState(button == null ? PadButton.None : WindowsControls.PadButtons[button],
                left, right, Connected: pad != 0));
            pressed.Clear();
            foreach (var action in bindings.Buttons.Keys)
                Require(input.State.Down(action) == desktop.State.Down(action) &&
                    input.State.Pressed(action) == desktop.State.Pressed(action) &&
                    input.State.Released(action) == desktop.State.Released(action), "Windows action " + action);
            foreach (var axis in bindings.Axes.Keys)
                Require(input.State.Axis(axis) == desktop.State.Axis(axis), "Windows axis " + axis);
#endif
            if (pad == 0) return;
            foreach (var name in ControlNames.PadButtons)
                Require(input.State.Down(name) == (name == button), name);
            Require(new Vector2(input.State.Axis("Pad.LeftX"), input.State.Axis("Pad.LeftY")) == left &&
                new Vector2(input.State.Axis("Pad.RightX"), input.State.Axis("Pad.RightY")) == right, "stick direction");
        }

        foreach (var (key, name) in SdlControls.Keys)
        {
            Key(key, name, true);
            Key(key, name, false);
            Tick();
            Require(input.State.Pressed(name), name);
            Tick();
            Require(input.State.Released(name), name);
        }
        Key((Keycode)'ㅁ', "A", true);
        Tick();
        Key((Keycode)'ㅇ', "D", true);
        Key((Keycode)'ㅁ', "A", false);
        Tick();
        Require(input.State.Down("either") && !input.State.Pressed("either"), "combined actions");
        input.State.ClearEdges();
#if WINDOWS
        desktop.State.ClearEdges();
#endif
        Tick();
        Require(input.State.Down("D") && !input.State.Pressed("D"), "held through restart");
        Key(Keycode.R, "R", true);
        input.Reset();
#if WINDOWS
        held.Clear();
        pressed.Clear();
        desktop.State.Reset();
#endif
        Tick();
        Require(!input.State.Down("D") && !input.State.Pressed("R"), "blur clears keys");
        input.Key(new() { Key = Keycode.LAlt, Type = EventType.KeyDown });
        Require(input.Key(new() { Key = Keycode.Return, Mod = Keymod.Alt, Type = EventType.KeyDown }) ==
            WindowAction.Fullscreen, "Alt+Enter");
        Tick();
        Require(!input.State.Down("Alt") && !input.State.Down("Enter"), "reserved keys");
        Require(input.Key(new() { Key = Keycode.F4, Mod = Keymod.Alt, Type = EventType.KeyDown }) ==
            WindowAction.Close, "Alt+F4");

        using var pads = new Gamepads(message => throw new Exception(message));
        void Drain()
        {
            while (PollEvent(out var ev))
            {
                if ((EventType)ev.Type == EventType.GamepadAdded) pads.Connect(ev.GDevice.Which);
                if ((EventType)ev.Type == EventType.GamepadRemoved) pads.Disconnect(ev.GDevice.Which);
            }
        }
        var desc = new VirtualJoystickDesc
        {
            Version = (uint)Marshal.SizeOf<VirtualJoystickDesc>(), Type = JoystickType.Gamepad,
            NAxes = 6, NButtons = 15, AxisMask = 0x3f, ButtonMask = 0x7fff
        };
        uint first = AttachVirtualJoystick(in desc), second = AttachVirtualJoystick(in desc);
        Require(first != 0 && second != 0, "attach virtual controllers");
        Drain();
        Require(pads.Current != 0 && GetGamepadID(pads.Current) == first, "first controller");
        var joystick = GetGamepadJoystick(pads.Current);
        string?[] names = ["A", "B", "X", "Y", "Back", null, "Start", "LeftStick", "RightStick", "LeftShoulder",
            "RightShoulder", "Up", "Down", "Left", "Right"];
        for (int i = 0; i < names.Length; ++i)
        {
            Require(SetJoystickVirtualButton(joystick, i, true), "virtual button");
            UpdateJoysticks();
            Tick(pads.Current, names[i] == null ? null : "Pad." + names[i]);
            Require(SetJoystickVirtualButton(joystick, i, false), "virtual release");
            UpdateJoysticks();
            Tick(pads.Current);
        }
        foreach (short value in new short[] { short.MinValue, -8690, -7849, 0, 7848, 7849, 7850, 8688, 8689, 8690, 32767 })
        foreach (var (x, y) in new (short, short)[] { (value, 0), (0, value), (value, value) })
        {
            for (int i = 0; i < 4; ++i)
                Require(SetJoystickVirtualAxis(joystick, i, i % 2 == 0 ? x : y), "virtual axis");
            UpdateJoysticks();
            Tick(pads.Current, null, x, y);
        }
        Require(DetachVirtualJoystick(first), "disconnect first");
        Drain();
        Require(pads.Current != 0 && GetGamepadID(pads.Current) == second, "controller handoff");
        Require(DetachVirtualJoystick(second), "disconnect second");
        Drain();
        Require(pads.Current == 0, "all controllers disconnected");
        Tick();
        Console.WriteLine("Input, gamepad boundaries and hotplug passed");
    }
}
