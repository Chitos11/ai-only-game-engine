// In a disposable generated project, edit the source scene while the guard is preparing.
using Engine.Cli;
using Engine.Gpu;
using static SDL3.SDL;

internal static class WindowTiming
{
    public static WindowCommand<Patrol, Buttons> Connect(WindowCommand<Patrol, Buttons> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<Patrol, Buttons>)command.Open(game, sync, warn);
            string path = Environment.GetEnvironmentVariable("TIMING_SCENE")!;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            bool edited = false;
            bool captured = false;
            host.Captured = pixels =>
            {
                if (captured || host.Game.Tick != 14 || host.Game.Enemy.Mode.Current != "Attack") return;
                string file = $"guard-{pixels.Width}x{pixels.Height}.rgba";
                File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, file), pixels.Rgba);
                captured = true;
            };
            host.NextFrame = () =>
            {
                if (timer.Elapsed.TotalSeconds > 40) throw new Exception("No scene update");
                Event focus = new() { Type = (uint)EventType.WindowFocusGained };
                PushEvent(ref focus);
                if (host.Game.Tick < 14) return TimeSpan.FromTicks(166667);
                if (!edited)
                {
                    if (host.Game.Enemy.Mode.Current != "Prepare") throw new Exception("Wrong initial guard");
                    File.WriteAllText(path, File.ReadAllText(path)
                        .Replace("\"duration\": 12", "\"duration\": 6")
                        .Replace("\"demo.clock\": {}", "\"demo.clock\": {\"fraction\": 50}"));
                    edited = true;
                }
                else if (captured)
                {
                    if (host.Game.Tick != 14 || host.Game.Enemy.Mode.EnteredTick != 12 || host.Game.Clock.Fraction != 50)
                        throw new Exception("Watched edit lost the clock");
                    Event quit = new() { Type = (uint)EventType.Quit };
                    PushEvent(ref quit);
                }
                return TimeSpan.Zero;
            };
            return host;
        }};
}
