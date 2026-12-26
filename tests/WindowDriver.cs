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
        if (++registrations > 1 && Environment.GetEnvironmentVariable("PROBE_FAULT") == "lost")
            throw new InvalidOperationException("lost");
    }

    static List<Keycode> Moves()
    {
        var moves = new List<Keycode>();
        using var replay = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data/win.json")));
        foreach (var segment in replay.RootElement.EnumerateArray())
        {
            var input = segment.GetProperty("input");
            int x = input.TryGetProperty("x", out var axis) ? axis.GetInt32() : 1;
            var key = x switch
            {
                1 => Keycode.D, -1 => Keycode.A,
                _ => input.GetProperty("y").GetInt32() < 0 ? Keycode.W : Keycode.S
            };
            moves.AddRange(Enumerable.Repeat(key, segment.GetProperty("ticks").GetInt32()));
        }
        return moves;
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
        Key(Keys.R, true);
        Tick();
        Key(Keys.R, false);
        Keys previous = Keys.None;
        foreach (var move in Moves())
        {
            var key = Enum.Parse<Keys>(move.ToString());
            if (previous != key)
            {
                if (previous != Keys.None) Key(previous, false);
                Key(key, true);
                previous = key;
            }
            Tick();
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

            int frames = 0;
            bool restarted = false, lost = false;
            Keycode previous = Keycode.Unknown;
            SetWindowSize(host.Surface.Handle, 320, 200);
            host.NextFrame = () =>
            {
                if (++frames > moves.Count + 100) throw new Exception("Game did not finish");
                Send(new Event { Type = (uint)EventType.WindowFocusGained });
                if (frames == 1)
                {
                    Key(Keycode.D, true);
                    Send(new Event { Type = (uint)EventType.WindowFocusLost });
                    Send(new Event { Type = (uint)EventType.WindowMinimized });
                }
                if (frames == 2) Send(new Event { Type = (uint)EventType.WindowRestored });
                if (frames <= 3 && host.Game.Tick != 0) throw new Exception("Advanced during pause or leaked key");
                var current = host.Game;
                if (current.Tick == 2 && !restarted)
                {
                    Key(Keycode.R, true);
                    Key(Keycode.R, false);
                    restarted = true;
                }
                if (current.Tick == 3 && !lost)
                {
                    Send(new Event { Type = (uint)EventType.RenderDeviceLost });
                    lost = true;
                }
                if (frames > 2)
                {
                    if (current.Finished)
                        Send(new Event { Type = (uint)EventType.RenderDeviceLost });
                    var key = current.Finished ? Keycode.Escape : moves[(int)current.Tick];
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
