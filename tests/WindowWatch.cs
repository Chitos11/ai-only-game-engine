// Compiled only into the disposable starter. Capture the last display list through the window's GPU.
using Engine.Gpu;
using Engine.Rendering;
using Starter;
using static SDL3.SDL;

internal static partial class WindowDriver
{
    public static void Watch(SdlWindow<Demo, Input> host, string file, Action<Keycode, bool> key)
    {
        if (Environment.GetEnvironmentVariable("PROBE_ART") is string data)
        {
            WatchImages(host, data, key);
            return;
        }
        var field = typeof(SdlWindow<Demo, Input>).GetField("frame",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        void Pixel(double fraction)
        {
            if (!host.Surface.Present((Frame2D)field.GetValue(host)!, true, out var pixels) || pixels == null)
                throw new Exception("Watch frame not presented");
            int x = (int)((100 + fraction * 600) * pixels.Width / 800);
            int y = 257 * pixels.Height / 450;
            int at = 4 * (y * pixels.Width + x);
            if (pixels.Rgba[at] != 82 || pixels.Rgba[at + 1] != 241 || pixels.Rgba[at + 2] != 203)
                throw new Exception("Player not at expected position");
            int Offset(int px) => 4 * (16 * pixels.Height / 450 * pixels.Width + px * pixels.Width / 800);
            for (int channel = 0; channel < 4; channel++)
                if (pixels.Rgba[Offset(148) + channel] != pixels.Rgba[Offset(180) + channel])
                    throw new Exception($"SDL clip differs from region at tick {host.Game.Tick}");
        }
        bool closing = Environment.GetEnvironmentVariable("PROBE_CLOSE") != null;
        bool asset = Environment.GetEnvironmentVariable("PROBE_ASSET") != null;
        bool edited = false, invalid = false;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        host.NextFrame = () =>
        {
            if (timer.Elapsed.TotalSeconds > 40) throw new Exception("No watched scene update");
            Event focus = new() { Type = (uint)EventType.WindowFocusGained };
            PushEvent(ref focus);
            if (host.Game.Tick == 0) key(Keycode.D, true);
            if (host.Game.Tick is 20 or 40) Pixel((double)host.Game.Tick / host.Game.Goal);
            if (host.Game.Tick < 60) return TimeSpan.FromTicks(166667);
            if (!edited)
            {
                key(Keycode.D, false);
                if (!closing) Pixel(.5);
                string next = File.ReadAllText(file).Replace("\"goal\": 120", "\"goal\": 240");
                if (asset)
                    next = next.Replace("\"starter.position\"", "\"starter.icon\":{\"region\":\"hero/wrong\"},\"starter.position\"");
                File.WriteAllText(file, next);
                edited = true;
            }
            else if (asset && FailedEdit && !invalid)
            {
                if (host.Game.Goal != 120 || host.Game.Tick != 60) throw new Exception("Bad asset replaced the game");
                Pixel(.5);
                File.WriteAllText(file, File.ReadAllText(file).Replace("hero/wrong", "hero/idle"));
                FailedEdit = false;
                invalid = true;
            }
            else if (asset && host.Game.Goal == 240)
            {
                if (!invalid) throw new Exception("Asset validation did not run");
                Pixel(.25);
                key(Keycode.Escape, true);
                return TimeSpan.FromTicks(166667);
            }
            else if (host.Game.Goal == 240 && !invalid)
            {
                if (closing) throw new Exception("Close didn't interrupt catch-up");
                Pixel(.25);
                File.WriteAllText(file, "{");
                invalid = true;
            }
            if (invalid && FailedEdit)
            {
                key(Keycode.Escape, true);
                return TimeSpan.FromTicks(166667);
            }
            return TimeSpan.Zero;
        };
    }
    static bool FailedEdit;
    public sealed class Output(TextWriter sink) : TextWriter
    {
        public override System.Text.Encoding Encoding => sink.Encoding;
        public override void WriteLine(string? line)
        {
            sink.WriteLine(line);
            Results++;
            if (line?.Contains("\"ok\":false") == true) FailedEdit = true;
        }
    }
}
