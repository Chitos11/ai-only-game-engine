using System.Runtime.InteropServices;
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
    Action Restart, Action<TGame, Frame2D> DrawFrame) where TInput : struct
{
    /// <summary>Install a verified round. Prepare fallible resources before assigning either reference.</summary>
    public Action<TGame, Recording<TInput>>? Replace { get; init; }
    public AudioLevels Levels { get; init; } = new();
    public Func<string?>? Music { get; init; }
    public Func<bool>? Paused { get; init; }
    public Action<Frame2D, double>? DrawBetweenTicks { get; init; }
    public Action<string>? WindowButton { get; init; }
    public Action<PointF>? Click { get; init; }
    public Action<PointF?>? Pointer { get; init; }
    /// <summary>SDL only. Elapsed absence and reason immediately before the next live Step.
    /// Include any simulation effect in that input to make it replayable.</summary>
    public Action<TimeSpan, ResumeReason>? Resumed { get; init; }
    /// <summary>Save between ticks on desktop minimize or Android stop. On Android this
    /// runs synchronously on the UI thread. Do not change the simulation or call SDL.</summary>
    public Action? Suspending { get; init; }
    /// <summary>SDL only. Called once after a normal exit, after the last drive check.</summary>
    public Action? Closed { get; init; }
}

public static class SdlWindow
{
    // SDL's Android activity owns one game thread. Never wait for the next PollEvent
    // from OnStop. The pump can block until the activity is already foreground again.
    internal static readonly object AndroidGate = new();
    internal static Action? Suspending;
    internal static bool AndroidPaused { get; private set; }

    /// <summary>Android host only. Call before base.OnStop and after base.OnStart.</summary>
    public static void SetAndroidVisible(bool visible)
    {
        if (!OperatingSystem.IsAndroid()) return;
        lock (AndroidGate)
        {
            if (AndroidPaused == !visible) return;
            AndroidPaused = !visible;
            if (!visible) Suspending?.Invoke();
        }
    }

    // Leave 10% for late wakeups and refresh-rate error so a blocking driver sets the pace.
    // Time spent updating, submitting and waiting in the driver already counts toward the budget.
    internal static double Rest(double hz, double elapsed) =>
        Math.Max(0, .9 / (hz > 0 ? hz : 60) - elapsed);

    public static WindowCommand<TGame, TInput> Command<TGame, TInput>(string title, Size canvas,
        InputProfile<TInput> profile,
        Func<TGame, Recording<TInput>?, Action<string>, PlaySession<TGame, TInput>> start,
        Func<IReadOnlyDictionary<string, string>>? sounds = null, Action<FrameDevice>? registerImages = null,
        Action<FrameDevice, Func<TGame>>? registerScene = null, ImageProfile? images = null)
        where TGame : Simulation<TInput> where TInput : struct =>
        new("sdl", (game, sync, warn) => new SdlWindow<TGame, TInput>(game, title, canvas, profile, start,
            sounds?.Invoke(), registerImages, sync, warn, registerScene, images?.Load()))
        { Canvas = canvas, RegistersScene = registerScene != null };
}

internal sealed partial class SdlWindow<TGame, TInput> : ISceneWindow<TGame, TInput>, IUiWindow<TGame, TInput>
    where TGame : Simulation<TInput> where TInput : struct
{
    readonly Size canvas;
    readonly bool syncRequested;
    readonly InputProfile<TInput> profile;
    readonly Func<TGame, Recording<TInput>?, Action<string>, PlaySession<TGame, TInput>> start;
    readonly SdlControls input;
    readonly Gamepads pads;
    readonly SdlAudio? audio;
    readonly FixedStepClock clock;
    Frame2D frame;
    readonly Stopwatch watch = new();
    readonly TGame initial;
    PlaySession<TGame, TInput>? session;
    SceneWatch<TGame, TInput>? scenes;
    bool focused = true, minimized;
    PointF? click;
    int stopping;
    PosixSignalRegistration? interrupt, terminate, quit;

    void Stop(PosixSignalContext signal)
    {
        signal.Cancel = true;
        if (Interlocked.Exchange(ref stopping, 1) != 0) Environment.Exit(130);
    }

    internal SdlAudio? Audio => audio;
    internal WindowSurface Surface { get; }
    internal Func<TimeSpan> NextFrame { get; set; }
    internal Func<System.DateTime> UtcNow { get; set; } = static () => System.DateTime.UtcNow;
    WindowActivity? activity;
    public UiSession<TGame, TInput>? Ui { private get; set; }
    public CanvasExpansion? Expansion { private get; set; }
    internal Action<FramePixels>? Captured { get; set; }
    CanvasView? presented;
    Size presentedLogical;
    public TGame Game => session?.Current() ?? initial;
    public string Driver => Surface.Driver;
    public string Device => Surface.Device;
    public bool Vsync => Surface.Vsync;

    internal SdlWindow(TGame game, string title, Size canvas, InputProfile<TInput> profile,
        Func<TGame, Recording<TInput>?, Action<string>, PlaySession<TGame, TInput>> start,
        IReadOnlyDictionary<string, string>? sounds, Action<FrameDevice>? registerImages, bool sync, Action<string> warn,
        Action<FrameDevice, Func<TGame>>? registerScene, SpriteImages? images = null)
    {
        frame = new Frame2D { Images = images };
        initial = game;
        syncRequested = sync;
        this.canvas = canvas;
        this.profile = profile;
        this.start = start;
        var state = profile.Load();
        state.Pressed("close");
        state.Pressed("restart");
        input = new(state);
        clock = new(game.TickRate);
        NextFrame = Elapsed;
        Surface = new(title, canvas, sync, warn, device =>
        {
            device.RegisterImages(frame.Images);
            registerImages?.Invoke(device);
            registerScene?.Invoke(device, () => Game);
        });
        try
        {
            if (!OperatingSystem.IsAndroid())
            {
                interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, Stop);
                terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, Stop);
                if (OperatingSystem.IsWindows()) quit = PosixSignalRegistration.Create(PosixSignal.SIGQUIT, Stop);
            }
            pads = new(warn);
            if (sounds != null) audio = new(sounds, warn);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    TimeSpan Elapsed()
    {
        var elapsed = watch.Elapsed;
        watch.Restart();
        return elapsed;
    }

    PointF? Pointer(PointF? point = null)
    {
        if (drive != null && point == null)
        {
            point = drive.Mouse;
            if (point == null) return null;
        }
        if (Expansion == null)
            return point is { } p ? Surface.Pointer(p, canvas) : Surface.Pointer(canvas);
        if (point == null)
        {
            GetMouseState(out float x, out float y);
            point = new(x, y);
        }
        return presented?.Pointer(point.Value, presentedLogical);
    }

    // A script may click in the new logical canvas in the very same step as a resize.
    // Interactive clicks still refer to the last frame actually presented to the player.
    void RefreshDrivenView()
    {
        if (drive == null || Expansion == null) return;
        if (!Surface.TryFit(frame, Expansion, out presentedLogical))
            throw new InvalidOperationException("Cannot fit the driven window to the canvas.");
        presented = frame.View;
        if (Ui == null) return;
        Ui.View = presented;
        Ui.Refresh(Game);
    }

    bool Events()
    {
        SyncEditor();
        while (PollEvent(out var ev))
        {
            if (drive != null && !SdlDrive.Accept(ev)) continue;
            // A second SDL window can take focus. Its gain must not undo our loss.
            if (drive == null && (activity != null || session?.Suspending != null) && ev.Window.WindowID != 0 &&
                (EventType)ev.Type is (EventType.WindowMinimized or EventType.WindowRestored or
                    EventType.WindowMaximized or EventType.WindowFocusLost or EventType.WindowFocusGained or
                    EventType.WindowCloseRequested) && ev.Window.WindowID != GetWindowID(Surface.Handle)) continue;
            switch ((EventType)ev.Type)
            {
                case EventType.Quit:
                case EventType.WindowCloseRequested: return false;
                case EventType.WindowMinimized:
                case EventType.WindowFocusLost:
                    // Android can deliver queued focus events only after returning.
                    // Use the earlier host timestamp below when available.
                    if (drive == null && !OperatingSystem.IsAndroid()) activity?.Leave(UtcNow());
                    if ((EventType)ev.Type == EventType.WindowMinimized)
                    {
                        if (!minimized && !OperatingSystem.IsAndroid()) session?.Suspending?.Invoke();
                        minimized = true;
                    }
                    else focused = false;
                    click = null;
                    Ui?.Layout.FinishComposition();
                    Ui?.Layout.Cancel();
                    SyncEditor();
                    input.Reset();
                    clock.Reset();
                    break;
                case EventType.WindowResized:
                case EventType.WindowPixelSizeChanged:
                    if (Expansion != null) Ui?.Layout.CancelHold();
                    RefreshDrivenView();
                    break;
                case EventType.WindowRestored:
                case EventType.WindowMaximized: minimized = false; SyncEditor(); break;
                case EventType.WindowFocusGained: focused = true; SyncEditor(); break;
                case EventType.TextEditing:
                case EventType.TextInput:
                    TextEvent(ev);
                    break;
                case EventType.KeyDown:
                case EventType.KeyUp:
                    if (!focused || minimized) break;
                    if (ev.Key.Type == EventType.KeyDown)
                    {
                        pendingEcho = null;
                        if (ev.Key.Key is not (Keycode.Return or Keycode.KpEnter)) submitAfterCommit = false;
                    }
                    if (input.Capture(ev.Key, editor != null))
                    {
                        if (editor != null && ev.Key.Type == EventType.KeyDown) EditKey(ev.Key);
                        break;
                    }
                    switch (input.Key(ev.Key))
                    {
                        case WindowAction.Close:
                            drive?.Close(Game.Tick);
                            return false;
                        case WindowAction.Fullscreen: Surface.ToggleFullscreen(); break;
                    }
                    break;
                case EventType.MouseWheel when focused && !minimized && Ui != null:
                    var wheel = ev.Wheel;
                    float sign = wheel.Direction == MouseWheelDirection.Flipped ? -1 : 1;
                    Ui.Layout.Wheel(Pointer(new(wheel.MouseX, wheel.MouseY)), wheel.X * sign, wheel.Y * sign);
                    break;
                case EventType.MouseButtonDown when focused && !minimized:
                    submitAfterCommit = false;
                    if (ev.Button.Button != ButtonLeft) break;
                    click = Pointer(new(ev.Button.X, ev.Button.Y));
                    Ui?.Layout.PointerDown(click);
                    SyncEditor();
                    if (editor != null) click = null;
                    break;
                case EventType.MouseMotion when focused && !minimized && editor != null:
                    Ui!.Layout.PointerMove(Pointer(new(ev.Motion.X, ev.Motion.Y)));
                    break;
                case EventType.MouseButtonUp when focused && !minimized && ev.Button.Button == ButtonLeft:
                    Ui?.Layout.PointerUp(Pointer(new(ev.Button.X, ev.Button.Y)));
                    SyncEditor();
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
        // An empty preedit can precede its commit in this pump. Without a
        // commit it is a cancellation, so a later character must not submit.
        if (editor?.Input is not { Composing: true }) submitAfterCommit = false;
        return true;
    }

    public void Watch(SceneWatch<TGame, TInput> changes)
    {
        session = start(initial, changes.Recording, name => audio?.Play(name));
        if (session.Replace == null)
            throw new ArgumentException("This game must implement PlaySession.Replace to use --watch.");
        changes.ReplaceImages = (images, install) =>
        {
            var next = new Frame2D { Images = images };
            Surface.Renderer.ReplaceImages(frame.Images, images, install);
            frame = next;
        };
        scenes = changes;
    }

    private void SyncAudio()
    {
        if (audio == null || session == null) return;
        bool pause = !focused || minimized || session.Paused?.Invoke() == true;
        if (OperatingSystem.IsAndroid())
        {
            lock (SdlWindow.AndroidGate) audio.Mixer.Paused = pause || SdlWindow.AndroidPaused;
        }
        else audio.Mixer.Paused = pause;
        audio.Mixer.SetMusic(session.Music?.Invoke());
    }

    public void Play(Recording<TInput>? tape)
    {
        session ??= start(initial, tape, name => audio?.Play(name));
        if (session.Resumed != null) activity = new(initial.TickRate, session.Resumed);
        if (!OperatingSystem.IsAndroid()) Run(session);
        else
        {
            lock (SdlWindow.AndroidGate) SdlWindow.Suspending = PauseAndroid;
            try { Run(session); }
            finally { lock (SdlWindow.AndroidGate) SdlWindow.Suspending = null; }
        }
        session.Closed?.Invoke();
    }

    System.DateTime? androidLeft;

    void PauseAndroid()
    {
        androidLeft ??= UtcNow();
        if (audio != null) audio.Mixer.Paused = true;
        session!.Suspending?.Invoke();
    }

    void Run(PlaySession<TGame, TInput> session)
    {
        Ui?.Actions.Validate(input.State);
        if (drive != null && Expansion != null) RefreshDrivenView();
        else Ui?.Refresh(Game);
        if (audio != null) audio.Mixer.Levels = session.Levels;
        SyncAudio();
        watch.Restart();
        if (drive == null) activity?.Frame(UtcNow(), true);
        while (Volatile.Read(ref stopping) == 0)
        {
            long startFrame = Stopwatch.GetTimestamp();
            if (drive != null && !drive.Begin(Game.Tick, Ui?.Layout, activity)) return;
            TimeSpan elapsed = drive == null ? NextFrame() : TimeSpan.Zero;
            if (!Events()) return;
            if (OperatingSystem.IsAndroid())
            {
                bool background;
                lock (SdlWindow.AndroidGate)
                {
                    background = SdlWindow.AndroidPaused;
                    if (androidLeft is { } left)
                    {
                        activity?.Leave(left);
                        androidLeft = null;
                        clock.Reset();
                        elapsed = TimeSpan.Zero;
                    }
                }
                if (background) { Delay(16); watch.Restart(); continue; }
            }
            if (drive == null) activity?.Frame(UtcNow(), focused && !minimized);
            SyncAudio();
            bool redraw = false;
            if (scenes != null && scenes.Pump(Environment.TickCount64, session.Replace!, session.Current, out bool imagesOnly))
            {
                SyncAudio();
                activity?.Edited();
                if (imagesOnly)
                {
                    // This redraw consumes no tick. Leave clicks and taps for the next live step.
                    if (focused && !minimized) input.BufferButtons(pads.Current);
                }
                else
                {
                    Ui?.Layout.ResetInputs();
                    SyncEditor();
                    // Replay uses Simulation.Step directly. No live input, sound rules or catch-up time.
                    if (focused && !minimized)
                    {
                        input.Update(pads.Current);
                        if (input.State.Pressed("close")) return;
                        input.State.ClearEdges();
                    }
                    click = null;
                }
                clock.Reset();
                if (scenes.Replaying)
                {
                    audio?.Pump();
                    Delay(1);
                    watch.Restart();
                    continue;
                }
                watch.Restart();
                elapsed = TimeSpan.Zero;
                // Show the edited scene even if the editor still has keyboard focus.
                redraw = true;
            }
            if ((!focused && !redraw) || minimized)
            {
                audio?.Pump();
                if (drive == null) Delay(16);
                watch.Restart();
                continue;
            }
            Size logical = default;
            bool resized = false;
            if (Expansion != null)
            {
                if (!Surface.TryFit(frame, Expansion, out logical))
                {
                    if (drive != null) throw new InvalidOperationException("Empty driven window.");
                    Delay(4);
                    continue;
                }
                resized = presented != frame.View || logical != presentedLogical;
                if (Ui != null)
                {
                    // Tick refreshes the new layout before consuming any completed click.
                    if (resized) Ui.Layout.CancelHold();
                    Ui.View = frame.View;
                }
            }
            int steps = drive?.Ticks ?? clock.AdvanceFrame(elapsed);
            var pad = drive?.Pad ?? pads.Current;
            if (steps == 0 && !redraw) input.BufferButtons(pad);
            for (int i = 0; i < steps; i++)
            {
                if (Volatile.Read(ref stopping) != 0) return;
                if (OperatingSystem.IsAndroid()) Monitor.Enter(SdlWindow.AndroidGate);
                try
                {
                    // Pause may have started and finished since the event pump.
                    if (OperatingSystem.IsAndroid() && (SdlWindow.AndroidPaused || androidLeft != null)) break;
                    input.Update(pad);
                    if (input.State.Pressed("close"))
                    {
                        drive?.Close(Game.Tick);
                        return;
                    }
                    if (input.State.Pressed("restart"))
                    {
                        input.State.ClearEdges();
                        clock.Reset();
                        click = null;
                        Ui?.Layout.ResetInputs();
                        SyncEditor();
                        session.Restart();
                        SyncAudio();
                        if (drive != null) continue;
                        break;
                    }
                    session.Pointer?.Invoke(Pointer());
                    if (click is { } point) session.Click?.Invoke(point);
                    click = null;
                    var resolved = profile.Resolve(input.State);
                    if (Ui != null) resolved = Ui.Tick(Game, input.State, resolved, session.WindowButton);
                    SyncEditor();
                    activity?.Dispatch();
                    session.Step(input.State, resolved);
                    SyncAudio();
                }
                finally
                {
                    if (OperatingSystem.IsAndroid()) Monitor.Exit(SdlWindow.AndroidGate);
                }
            }
            audio?.Pump();
            if (Surface.Suspended) { Delay(16); continue; }
            // The previous sample belongs to another world, even for a self-transition.
            if (session.DrawBetweenTicks is { } draw && (Game.Scene == null || Game.Tick != Game.SceneStartTick))
                draw(frame, clock.Fraction);
            else session.DrawFrame(Game, frame);
            Ui?.Draw(Game, frame, resized ? null : Pointer());
            SyncEditor();
            frame.End();
            if (!Surface.Present(frame, Captured != null, out var capture))
            {
                // Until a new frame reaches the display, hits still belong to the previous layout.
                if (resized && Ui != null && presented != null)
                {
                    Ui.View = presented;
                    Ui.Refresh(Game);
                }
                Delay(4);
                continue;
            }
            presented = frame.View;
            presentedLogical = logical;
            UpdateInputArea();
            if (capture != null) Captured?.Invoke(capture);
            if (drive == null && syncRequested && Vsync)
            {
                var mode = GetCurrentDisplayMode(GetDisplayForWindow(Surface.Handle));
                var rate = mode?.RefreshRate ?? 0;
                double rest = SdlWindow.Rest(rate, Stopwatch.GetElapsedTime(startFrame).TotalSeconds);
                if (rest > 0) DelayPrecise((ulong)(rest * 1e9));
            }
        }
    }

    public void Dispose()
    {
        if (editor != null) StopTextInput(Surface.Handle);
        drive?.Dispose();
        audio?.Dispose();
        pads?.Dispose();
        Surface.Dispose();
        interrupt?.Dispose();
        terminate?.Dispose();
        quit?.Dispose();
    }
}
