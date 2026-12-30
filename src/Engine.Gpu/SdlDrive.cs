using System.Drawing;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Rendering;
using static SDL3.SDL;

namespace Engine.Gpu;

internal sealed partial class SdlWindow<TGame, TInput> : IDrivenWindow<TGame>
    where TGame : Simulation<TInput> where TInput : struct
{
    SdlDrive? drive;

    void IDrivenWindow<TGame>.Drive(WindowDrive script, Func<TGame, JsonElement> inspect) =>
        drive = new(script, () => inspect(Game), Surface.Handle, canvas, () => Expansion);
}

// Feed the same SDL event pump and control mapping as a player. Only the test clock,
// event source and gamepad selection differ from interactive play.
internal sealed class SdlDrive(WindowDrive script, Func<JsonElement> inspect, nint window, Size canvas,
    Func<CanvasExpansion?> expansion) : IDisposable
{
    // All injected event types have a window ID at the same offset in the SDL union.
    // Never accept ambient keyboard, IME, window-manager or mouse events as script input.
    const uint Source = uint.MaxValue;
    const string BackgroundEvents = "SDL_JOYSTICK_ALLOW_BACKGROUND_EVENTS";
    string? previousBackground;
    bool restoreBackground;
    int index = -1, remaining;
    nint joystick, gamepad, text;
    uint device;
    bool focused = true, minimized;
    public nint Pad => gamepad;
    public PointF? Mouse { get; private set; }
    public int Ticks { get; private set; }

    public static bool Accept(Event ev) =>
        (EventType)ev.Type is EventType.RenderDeviceLost or EventType.RenderDeviceReset or EventType.RenderTargetsReset ||
        ev.Window.WindowID == Source;

    static void Send(Event ev)
    {
        ev.Window.WindowID = Source;
        if (!PushEvent(ref ev)) throw new InvalidOperationException(GetError());
    }

    static void WindowEvent(EventType type) => Send(new Event { Type = (uint)type });

    void Attach()
    {
        if (joystick != 0) return;
        // SDL otherwise drops joystick transitions when the desktop gives another app focus.
        // The script's own focus changes are still handled in Apply.
        previousBackground = GetHint(BackgroundEvents);
        if (previousBackground != "1")
        {
            if (!SetHintWithPriority(BackgroundEvents, "1", HintPriority.Override))
                throw new InvalidOperationException("Cannot enable background input for the virtual gamepad.");
            restoreBackground = true;
        }
        var desc = new VirtualJoystickDesc
        {
            Version = (uint)Marshal.SizeOf<VirtualJoystickDesc>(), Type = JoystickType.Gamepad,
            NAxes = 6, NButtons = 15, AxisMask = 63, ButtonMask = 32767
        };
        device = AttachVirtualJoystick(in desc);
        if (device == 0 || (joystick = OpenJoystick(device)) == 0 || (gamepad = OpenGamepad(device)) == 0)
            throw new InvalidOperationException(GetError());
    }

    void Key(string name, bool down)
    {
        if (ControlNames.PadButtons.Contains(name))
        {
            Attach();
            var button = SdlControls.Buttons.First(b => b.Name == name).Code;
            if (!SetJoystickVirtualButton(joystick, (int)button, down)) throw new InvalidOperationException(GetError());
            return;
        }
        var key = SdlControls.Keys.First(pair => pair.Value == name).Key;
        Send(new Event { Key = new() { Type = down ? EventType.KeyDown : EventType.KeyUp, Key = key, Down = down } });
    }

    void Axis(string name, float value)
    {
        Attach();
        int axis = (int)Enum.Parse<GamepadAxis>(name["Pad.".Length..]);
        short raw = (short)Math.Round(value * (value < 0 ? 32768 : 32767));
        if (!SetJoystickVirtualAxis(joystick, axis, raw)) throw new InvalidOperationException(GetError());
    }

    void ReleasePad()
    {
        if (joystick == 0) return;
        foreach (var name in ControlNames.PadButtons) Key(name, false);
        foreach (var name in ControlNames.Sticks) Axis(name, 0);
        UpdateJoysticks();
    }

    // Invert WindowCoordinates.Pointer, including high-DPI drawable scaling and letterboxing.
    void Pointer(DrivePointer pointer)
    {
        GetWindowSize(window, out int w, out int h);
        GetWindowSizeInPixels(window, out int width, out int height);
        if (w < 1 || h < 1 || width < 1 || height < 1) throw new InvalidOperationException("Empty window.");
        var view = expansion()?.Fit(new(width, height));
        float scale = Math.Min((float)width / canvas.Width, (float)height / canvas.Height);
        var bounds = view?.Viewport ?? new RectangleF((width - canvas.Width * scale) / 2,
            (height - canvas.Height * scale) / 2, canvas.Width * scale, canvas.Height * scale);
        var units = view?.Canvas ?? canvas;
        float x = (bounds.X + pointer.X * bounds.Width / units.Width) * w / width;
        float y = (bounds.Y + pointer.Y * bounds.Height / units.Height) * h / height;
        Mouse = new(x, y);
        Send(new Event { Motion = new() { Type = EventType.MouseMotion, X = x, Y = y } });
        if (pointer.Button != null)
        {
            bool down = pointer.Button == "down";
            Send(new Event { Button = new() { Type = down ? EventType.MouseButtonDown : EventType.MouseButtonUp,
                Button = ButtonLeft, Down = down, X = x, Y = y } });
        }
        if (pointer.Wheel != 0)
            Send(new Event { Wheel = new() { Type = EventType.MouseWheel, MouseX = x, MouseY = y, Y = pointer.Wheel } });
    }

    void Apply(DriveStep step)
    {
        if (step.Resize is { } size)
        {
            bool resized = SetWindowSize(window, size.Width, size.Height) && SyncWindow(window);
            // A successfully processed request can still be constrained by the window manager.
            bool measured = GetWindowSize(window, out int width, out int height);
            if (!resized || !measured || width != size.Width || height != size.Height)
            {
                string actual = measured ? $"{width}x{height}" : "unavailable";
                throw new InvalidDataException($"Drive step {index + 1} resize: requested {size.Width}x{size.Height}, actual {actual}.");
            }
            WindowEvent(EventType.WindowResized);
        }
        if (step.Focus is bool nextFocus)
        {
            focused = nextFocus;
            WindowEvent(focused ? EventType.WindowFocusGained : EventType.WindowFocusLost);
        }
        if (step.Minimized is bool hide)
        {
            minimized = hide;
            WindowEvent(hide ? EventType.WindowMinimized : EventType.WindowRestored);
        }
        if (!focused || minimized)
        {
            ReleasePad();
            Mouse = null;
            return;
        }

        if (step.Up != null) foreach (string key in step.Up) Key(key, false);
        if (step.Down != null) foreach (string key in step.Down) Key(key, true);
        if (step.Sticks != null) foreach (var pair in step.Sticks) Axis(pair.Key, pair.Value);
        if (joystick != 0) UpdateJoysticks();
        if (step.Pointer != null) Pointer(step.Pointer);
        if (step.Text != null)
        {
            text = Marshal.StringToCoTaskMemUTF8(step.Text);
            var ev = new Event { Type = (uint)EventType.TextInput };
            ev.Text.Text = text;
            Send(ev);
        }
    }

    UiLayout? ui;
    string? before;

    void Check(long tick)
    {
        try { script.Check(index, tick, inspect); }
        catch (InvalidDataException error) when (ui != null)
        {
            throw new InvalidDataException($"{error.Message} UI focus before: {before ?? "none"}, after: {ui.FocusedName ?? "none"}.", error);
        }
    }

    public bool Begin(long tick, UiLayout? layout = null, WindowActivity? activity = null)
    {
        // The previous pump has now consumed the pointer in SDL_TextInputEvent.
        if (text != 0) { Marshal.FreeCoTaskMem(text); text = 0; }
        if (remaining == 0)
        {
            if (index >= 0) Check(tick);
            if (++index == script.Steps.Length) return false;
            var step = script.Steps[index];
            ui = layout;
            before = ui?.FocusedName;
            Apply(step);
            remaining = focused && !minimized ? step.Ticks : 0;
            if (!focused || minimized) activity?.Skip(step.Ticks);
        }
        // Never share a presentation interval across input or assertion boundaries.
        Ticks = Math.Min(remaining, 5);
        remaining -= Ticks;
        return true;
    }

    public void Close(long tick)
    {
        Check(tick);
        if (index + 1 != script.Steps.Length || remaining != 0)
            throw new InvalidDataException($"Drive step {index + 1} closed the window before the script ended.");
    }

    public void Dispose()
    {
        if (text != 0) Marshal.FreeCoTaskMem(text);
        if (gamepad != 0) CloseGamepad(gamepad);
        if (joystick != 0) CloseJoystick(joystick);
        if (device != 0) DetachVirtualJoystick(device);
        if (restoreBackground)
        {
            ResetHint(BackgroundEvents);
            if (previousBackground != null && GetHint(BackgroundEvents) != previousBackground)
                SetHint(BackgroundEvents, previousBackground);
        }
    }
}
