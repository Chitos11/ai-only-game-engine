using System.Diagnostics;
using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Rendering;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>One game's play rules shared by desktop hosts, including replacement of the game on restart.</summary>
public sealed record PlaySession<TGame, TInput>(Func<TGame> Current, Action<ControlState, TInput> Step,
    Action Restart, Action<TGame, Frame2D> DrawFrame)
{
    public Action<Frame2D, double>? DrawBetweenTicks { get; init; }
    public Action<PointF?>? Pointer { get; init; }
}

public static class SdlWindow
{
    public static WindowCommand<TGame, TInput> Command<TGame, TInput>(string title, Size canvas,
        InputProfile<TInput> profile,
        Func<TGame, Recording<TInput>?, Action<string>, PlaySession<TGame, TInput>> start,
        Func<IReadOnlyDictionary<string, string>>? sounds = null, Action<FrameDevice>? registerImages = null)
        where TGame : Simulation<TInput> where TInput : struct =>
        new("sdl", (game, sync, warn) => new SdlWindow<TGame, TInput>(game, title, canvas, profile, start,
            sounds?.Invoke(), registerImages, sync, warn));
}

internal sealed class SdlWindow<TGame, TInput> : IPlayWindow<TGame, TInput>
    where TGame : Simulation<TInput> where TInput : struct
{
    readonly Size canvas;
    readonly InputProfile<TInput> profile;
    readonly Func<TGame, Recording<TInput>?, Action<string>, PlaySession<TGame, TInput>> start;
    readonly SdlControls input;
    readonly Gamepads pads;
    readonly SdlAudio? audio;
    readonly FixedStepClock clock;
    readonly Frame2D frame = new();
    readonly Stopwatch watch = new();
    readonly TGame initial;
    PlaySession<TGame, TInput>? session;
    bool focused = true, minimized;

    internal WindowSurface Surface { get; }
    internal Func<TimeSpan> NextFrame { get; set; }
    public TGame Game => session?.Current() ?? initial;
    public string Driver => Surface.Driver;
    public string Device => Surface.Device;
    public bool Vsync => Surface.Vsync;

    internal SdlWindow(TGame game, string title, Size canvas, InputProfile<TInput> profile,
        Func<TGame, Recording<TInput>?, Action<string>, PlaySession<TGame, TInput>> start,
        IReadOnlyDictionary<string, string>? sounds, Action<FrameDevice>? registerImages, bool sync, Action<string> warn)
    {
        initial = game;
        this.canvas = canvas;
        this.profile = profile;
        this.start = start;
        var state = profile.Load();
        state.Pressed("close");
        state.Pressed("restart");
        input = new(state);
        clock = new(game.TickRate);
        NextFrame = Elapsed;
        Surface = new(title, canvas, sync, warn, registerImages);
        try
        {
            pads = new(warn);
            if (sounds != null) audio = new(sounds, warn);
        }
        catch
        {
            pads?.Dispose();
            Surface.Dispose();
            throw;
        }
    }

    TimeSpan Elapsed()
    {
        var elapsed = watch.Elapsed;
        watch.Restart();
        return elapsed;
    }

    bool Events()
    {
        while (PollEvent(out var ev))
        {
            switch ((EventType)ev.Type)
            {
                case EventType.Quit:
                case EventType.WindowCloseRequested: return false;
                case EventType.WindowMinimized:
                case EventType.WindowFocusLost:
                    if ((EventType)ev.Type == EventType.WindowMinimized) minimized = true;
                    else focused = false;
                    input.Reset();
                    clock.Reset();
                    break;
                case EventType.WindowRestored:
                case EventType.WindowMaximized: minimized = false; break;
                case EventType.WindowFocusGained: focused = true; break;
                case EventType.KeyDown:
                case EventType.KeyUp:
                    if (!focused || minimized) break;
                    switch (input.Key(ev.Key))
                    {
                        case WindowAction.Close: return false;
                        case WindowAction.Fullscreen: Surface.ToggleFullscreen(); break;
                    }
                    break;
                case EventType.GamepadAdded: pads.Connect(ev.GDevice.Which); break;
                case EventType.GamepadRemoved: pads.Disconnect(ev.GDevice.Which); break;
                case EventType.AudioDeviceRemoved when !ev.ADevice.Recording: audio?.Disconnect(); break;
                case EventType.AudioDeviceAdded when !ev.ADevice.Recording: audio?.Connect(); break;
                case EventType.RenderDeviceLost:
                case EventType.RenderDeviceReset:
                case EventType.RenderTargetsReset: Surface.Invalidate(); break;
            }
        }
        return true;
    }

    public void Play(Recording<TInput>? tape)
    {
        session = start(initial, tape, name => audio?.Play(name));
        watch.Restart();
        while (true)
        {
            TimeSpan elapsed = NextFrame();
            if (!Events()) return;
            if (!focused || minimized)
            {
                audio?.Pump();
                Delay(16);
                watch.Restart();
                continue;
            }
            int steps = clock.AdvanceFrame(elapsed);
            for (int i = 0; i < steps; i++)
            {
                input.Update(pads.Current);
                if (input.State.Pressed("close")) return;
                if (input.State.Pressed("restart"))
                {
                    input.State.ClearEdges();
                    clock.Reset();
                    session.Restart();
                    break;
                }
                session.Pointer?.Invoke(Surface.Pointer(canvas));
                session.Step(input.State, profile.Resolve(input.State));
            }
            audio?.Pump();
            if (Surface.Suspended) { Delay(16); continue; }
            if (session.DrawBetweenTicks is { } draw) draw(frame, clock.Fraction);
            else session.DrawFrame(Game, frame);
            frame.End();
            if (!Surface.Present(frame)) Delay(4);
        }
    }

    public void Dispose()
    {
        audio?.Dispose();
        pads.Dispose();
        Surface.Dispose();
    }
}
