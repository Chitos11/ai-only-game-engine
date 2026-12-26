// Compiled into a disposable generated project by check_window.py.
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using static SDL3.SDL;

internal static class WindowDriver
{
    static int registrations;

    public static void Register(FrameDevice device)
    {
        if (++registrations > 1 && Environment.GetEnvironmentVariable("PROBE_FAULT") == "lost")
            throw new InvalidOperationException("lost");
    }

    public static WindowCommand<T, I> Connect<T, I>(WindowCommand<T, I> command)
        where T : Simulation<I> where I : struct =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<T, I>)command.Open(game, sync, warn);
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
