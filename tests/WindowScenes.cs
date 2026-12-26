// Compiled into the documented game by check_scenes.py.
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;
using Starter;
using static SDL3.SDL;

internal static class WindowScenes
{
    public static readonly SoundProfile<Demo, Input> Sounds = new("", ["step"], initial =>
    {
        int last = initial.X;
        return (game, emit) =>
        {
            if (game.X != last) emit("step");
            last = game.X;
        };
    });

    public static void CheckSound(Demo game, SoundProfile<Demo, Input>.Session track)
    {
        int expected = game.SceneStartTick == game.Tick ? 0 : 1;
        if (track.Collect().Count != expected || track.Collect().Count != 0)
            throw new Exception($"Wrong sound requests at tick {game.Tick}");
    }

    public static WindowCommand<Demo, Input> Connect(WindowCommand<Demo, Input> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<Demo, Input>)command.Open(game, sync, warn);
            var field = host.GetType().GetField("frame",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
            int frames = 0;
            bool restarted = false;
            string? first = game.Scene;
            host.NextFrame = () =>
            {
                if (++frames > 100) throw new Exception("Round timed out");
                var current = host.Game;
                var expectedMusic = current.Scene is "one" or "two" ? current.Scene : null;
                if (host.Audio == null || host.Audio.Mixer.Current != expectedMusic)
                    throw new Exception($"SDL music mismatch at tick {current.Tick} in {current.Scene}");
                if (current.Tick > 0 || restarted)
                {
                    if (!host.Surface.Present((Frame2D)field.GetValue(host)!, true, out var pixels) || pixels == null)
                        throw new Exception("No presented scene");
                    int x = (int)((100 + 600.0 * current.X / current.Goal) * pixels.Width / 800);
                    int y = 257 * pixels.Height / 450;
                    int at = 4 * (y * pixels.Width + x);
                    if (pixels.Rgba[at] != 82 || pixels.Rgba[at + 1] != 241 || pixels.Rgba[at + 2] != 203)
                        throw new Exception($"Player pixel mismatch at tick {current.Tick}");
                    if (current.Tick == 0 && current.Scene != first) throw new Exception("Wrong restart scene");
                }
                void Send(Event ev)
                {
                    if (!PushEvent(ref ev)) throw new Exception(GetError());
                }
                void Key(Keycode code, bool down) => Send(new Event
                {
                    Key = new() { Type = down ? EventType.KeyDown : EventType.KeyUp, Down = down, Key = code }
                });
                Send(new Event { Type = (uint)EventType.WindowFocusGained });
                if (current.Tick == 4 && !restarted)
                {
                    Key(Keycode.R, true);
                    Key(Keycode.R, false);
                    restarted = true;
                }
                else if (current.Finished) Key(Keycode.Escape, true);
                else if (current.Tick == 0) Key(Keycode.D, true);
                return TimeSpan.FromTicks(166667);
            };
            return host;
        }};
}
