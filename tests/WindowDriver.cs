// Compiled into a disposable generated project by check_window.py.
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using static SDL3.SDL;

internal static partial class WindowDriver
{
    static partial void CheckMute();
    static int registrations;

    public static int Finish(int result)
    {
        if (WasInit(InitFlags.Video | InitFlags.Audio | InitFlags.Gamepad) != 0)
            throw new Exception("A subsystem was left running after play");
        return result;
    }

    public static void Register(FrameDevice device)
    {
        if (Environment.GetEnvironmentVariable("PROBE_ART") != null)
            device.RegisterImage("custom", 1, 1, [255, 255, 255, 255]);
        if (++registrations > 1 && Environment.GetEnvironmentVariable("PROBE_FAULT") == "lost")
            throw new InvalidOperationException("lost");
    }

    static readonly bool City = Environment.GetEnvironmentVariable("PROBE_CITY") == "1";
    readonly record struct Move(Keycode Direction, bool Jump);
    static List<Move> Moves()
    {
        var moves = new List<Move>();
        using var replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data/win.json")));
        foreach (var segment in replay.RootElement.EnumerateArray())
        {
            var input = segment.GetProperty("input");
            int x = input.TryGetProperty("x", out var axis) ? axis.GetInt32() : 1;
            var key = x switch
            {
                1 => Keycode.D, -1 => Keycode.A,
                _ => (input.TryGetProperty("z", out var z) ? z : input.GetProperty("y")).GetInt32() < 0
                    ? Keycode.W : Keycode.S
            };
            var move = new Move(key, input.TryGetProperty("jump", out var jump) && jump.GetBoolean());
            moves.AddRange(Enumerable.Repeat(move, segment.GetProperty("ticks").GetInt32()));
        }
        return moves;
    }

    // Press and release before the same tick. Save, move, load, unpause, mute and resume.
    static void CityStep(int i, Action<Keycode, bool> key, Action click)
    {
        if (i == 0) key(Keycode.D, true);
        if (i is 18 or 21 or 72) click();
        var tap = i switch
        {
            22 or 75 => Keycode.M, 70 => Keycode.F9,
            65 when Environment.GetEnvironmentVariable("PROBE_LOAD_EXISTING") == null => Keycode.F5,
            76 or 78 => Keycode.P, 80 => Keycode.Escape, _ => Keycode.Unknown
        };
        if (tap == Keycode.Unknown) return;
        key(tap, true);
        key(tap, false);
    }

#if WINDOWS
    public static void Desktop(Engine.Windows.GameWindow window)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic;
        var type = typeof(Engine.Windows.GameWindow);
        var advance = type.GetMethod("Advance", flags)!;
        void Key(Keys key, bool down) => type.GetMethod(down ? "OnKeyDown" : "OnKeyUp", flags)!
            .Invoke(window, [new KeyEventArgs(key)]);
        void Tick() => advance.Invoke(window, [TimeSpan.FromTicks(166667)]);
        if (City)
        {
            void Click()
            {
                var size = window.ClientSize;
                float scale = Math.Min(size.Width / 960f, size.Height / 640f);
                int x = (int)(size.Width / 2 + scale * (850 - 480));
                int y = (int)(size.Height / 2 + scale * (44 - 320));
                type.GetMethod("OnMouseDown", flags)!.Invoke(window, [new MouseEventArgs(MouseButtons.Left, 1, x, y, 0)]);
            }
            for (int i = 0; i <= 80; i++)
            {
                CityStep(i, (k, down) => Key(Enum.Parse<Keys>(k.ToString()), down), Click);
                Tick();
            }
            return;
        }
        Key(Keys.R, true);
        Tick();
        Key(Keys.R, false);
        Keys previous = Keys.None;
        foreach (var move in Moves())
        {
            var key = Enum.Parse<Keys>(move.Direction.ToString());
            if (previous != key)
            {
                if (previous != Keys.None) Key(previous, false);
                Key(key, true);
                previous = key;
            }
            if (move.Jump) Key(Keys.Space, true);
            Tick();
            if (move.Jump) Key(Keys.Space, false);
        }
        Key(Keys.Escape, true);
        Tick();
    }
#endif

    public static WindowCommand<T, I> Connect<T, I>(WindowCommand<T, I> command)
        where T : Simulation<I> where I : struct =>
        command with { Open = (game, sync, warn) =>
        {
            CheckMute();
            var host = (SdlWindow<T, I>)command.Open(game, sync, warn);
            var moves = Moves();

            void Send(Event ev)
            {
                if (!PushEvent(ref ev)) throw new Exception(GetError());
            }
            void Key(Keycode key, bool down) => Send(new Event
            {
                Key = new() { Type = down ? EventType.KeyDown : EventType.KeyUp, Down = down, Key = key }
            });

            void ClickAt(bool margin = false)
            {
                GetWindowSize(host.Surface.Handle, out int w, out int h);
                float scale = Math.Min(w / 960f, h / 640f);
                var button = new MouseButtonEvent
                {
                    Type = EventType.MouseButtonDown, Button = ButtonLeft, Down = true,
                    X = margin ? 0 : w * .5f + scale * (850 - 480), Y = h * .5f + scale * (44 - 320)
                };
                Send(new Event { Button = button });
                button.Type = EventType.MouseButtonUp;
                button.Down = false;
                Send(new Event { Button = button });
            }
            int frames = 0;
            bool restarted = false, lost = false, jumping = false;
            Keycode previous = Keycode.Unknown;
            // The first synthetic click must be measured after the asynchronous resize.
            if (!SetWindowSize(host.Surface.Handle, 320, 200)) throw new Exception(GetError());
            SyncWindow(host.Surface.Handle);
            PumpEvents();
            host.NextFrame = () =>
            {
                if (++frames > moves.Count + 100) throw new Exception("Game did not finish");
                Send(new Event { Type = (uint)EventType.WindowFocusGained });
                if (City)
                {
                    CityStep(frames - 1, Key, () => ClickAt());
                    return TimeSpan.FromTicks(166667);
                }
                if (frames == 1)
                {
                    Key(Keycode.D, true);
                    ClickAt();
                    Send(new Event { Type = (uint)EventType.WindowFocusLost });
                    Send(new Event { Type = (uint)EventType.WindowMinimized });
                }
                if (frames == 2)
                {
                    Send(new Event { Type = (uint)EventType.WindowRestored });
                    return TimeSpan.Zero;
                }
                if (frames <= 3 && host.Game.Tick != 0) throw new Exception("Advanced during pause or leaked key");
                var current = host.Game;
                if (current.Tick == 2 && !restarted)
                {
                    ClickAt();
                    Key(Keycode.R, true);
                    Key(Keycode.R, false);
                    restarted = true;
                }
                if (current.Tick == 3 && !lost)
                {
                    if (typeof(T).Name == "CourierGame") ClickAt(margin: true);
                    Send(new Event { Type = (uint)EventType.RenderDeviceLost });
                    lost = true;
                }
                if (frames > 2)
                {
                    if (current.Finished)
                        Send(new Event { Type = (uint)EventType.RenderDeviceLost });
                    var move = current.Finished ? new Move(Keycode.Escape, false) : moves[(int)current.Tick];
                    if (move.Jump != jumping)
                    {
                        jumping = move.Jump;
                        Key(Keycode.Space, jumping);
                    }
                    var key = move.Direction;
                    if (key != previous)
                    {
                        if (previous != Keycode.Unknown) Key(previous, false);
                        Key(key, true);
                        previous = key;
                    }
                }
                return TimeSpan.FromTicks(166667);
            };
            return host;
        }};
}
