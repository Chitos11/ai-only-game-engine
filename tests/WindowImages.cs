// Built into the disposable starter by check_window.py. Use the real command, window and GPU.
using System.Diagnostics;
using System.Reflection;
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;
using Starter;
using static SDL3.SDL;

internal static partial class WindowDriver
{
    static int Results;

    static readonly string? Tap = Environment.GetEnvironmentVariable("PROBE_TAP");
    static int clicks, steps;

    public static PlaySession<Demo, Input> Observe(PlaySession<Demo, Input> session) => Tap == null ? session : session with
    {
        Click = _ => clicks++,
        Step = (actions, input) =>
        {
            bool first = steps++ == 0;
            if (clicks != (first ? 1 : 0) || actions.Pressed("right") != first || input.Right != first)
                throw new Exception($"{Tap} step {steps}: clicks={clicks}, pressed={actions.Pressed("right")}, right={input.Right}");
            clicks = 0;
            session.Step(actions, input);
        }
    };

    static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(target)!;

    static void TapDuringEdit(SdlWindow<Demo, Input> host, string data, Action<Keycode, bool> key)
    {
        int frame = 0;
        uint pad = 0;
        nint stick = 0;
        host.NextFrame = () =>
        {
            Event focus = new() { Type = (uint)EventType.WindowFocusGained };
            PushEvent(ref focus);
            switch (frame++)
            {
                case 0:
                    if (Tap != "control")
                    {
                        string hero = Path.Combine(data, "hero.png");
                        if (Tap == "reject") File.WriteAllBytes(hero, [137, 80, 78]);
                        else File.Copy(Path.Combine(data, "green.png"), hero, true);
                        // Finish two worker reads before queuing the events. The real frame loop
                        // consumes the second result immediately after polling SDL.
                        var watch = Field<SceneWatch<Demo, Input>>(host, "scenes");
                        var files = Field<WatchFiles>(watch, "files");
                        files.Confirm();
                        Field<Task>(files, "read").GetAwaiter().GetResult();
                        if (files.Poll(Environment.TickCount64) != null) throw new Exception("Unstable edit");
                        files.Confirm();
                        Field<Task>(files, "read").GetAwaiter().GetResult();
                    }
                    if (Tap == "pad")
                    {
                        var desc = new VirtualJoystickDesc
                        {
                            Version = (uint)System.Runtime.InteropServices.Marshal.SizeOf<VirtualJoystickDesc>(),
                            Type = JoystickType.Gamepad, NAxes = 6, NButtons = 15, AxisMask = 0x3f, ButtonMask = 0x7fff
                        };
                        pad = AttachVirtualJoystick(in desc);
                        stick = OpenJoystick(pad);
                        if (stick == 0 || !SetJoystickVirtualButton(stick, (int)GamepadButton.DPadRight, true)) throw new Exception(GetError());
                        UpdateJoysticks();
                    }
                    else
                    {
                        key(Keycode.D, true);
                        key(Keycode.D, false);
                    }
                    GetWindowSize(host.Surface.Handle, out int w, out int h);
                    Event click = new() { Button = new() { Type = EventType.MouseButtonDown, Button = ButtonLeft,
                        Down = true, X = w / 2f, Y = h / 2f } };
                    PushEvent(ref click);
                    click.Button.Type = EventType.MouseButtonUp;
                    click.Button.Down = false;
                    PushEvent(ref click);
                    return TimeSpan.Zero;
                case 1:
                    if (Results != (Tap == "control" ? 0 : 1) || FailedEdit != (Tap == "reject") || steps != 0)
                        throw new Exception($"Missed {Tap} frame");
                    if (stick != 0)
                    {
                        if (!SetJoystickVirtualButton(stick, (int)GamepadButton.DPadRight, false)) throw new Exception(GetError());
                        UpdateJoysticks();
                    }
                    break;
                case 3:
                    if (stick != 0)
                    {
                        CloseJoystick(stick);
                        if (!DetachVirtualJoystick(pad)) throw new Exception(GetError());
                    }
                    if (steps != 2 || host.Game.Tick != 2) throw new Exception($"Unexpected {Tap} ticks");
                    key(Keycode.Escape, true);
                    break;
            }
            return TimeSpan.FromTicks(166667);
        };
    }

    static void WatchImages(SdlWindow<Demo, Input> host, string data, Action<Keycode, bool> key)
    {
        if (Tap != null)
        {
            TapDuringEdit(host, data, key);
            return;
        }
        string PathOf(string file) => Path.Combine(data, file);
        string hero = PathOf("hero.png"), list = PathOf("images.json");
        var timer = Stopwatch.StartNew();
        int phase = 0;
        long baseline = 0;
        void Copy(string file, string path)
        {
            File.Copy(PathOf(file), path, true);
            if (path == hero) File.SetLastWriteTimeUtc(hero, System.DateTime.UnixEpoch.AddDays(18000).AddSeconds(phase * 2));
        }

        void Measure()
        {
            var watch = Field<SceneWatch<Demo, Input>>(host, "scenes");
            var device = host.Surface.Renderer;
            var game = host.Game;
            string hash = game.StateHash();
            var tape = watch.Recording;
            var inputs = tape.Segments.ToArray();
            Func<Demo> current = () => host.Game;
            Action<Demo, Recording<Input>> replace = (_, _) => throw new Exception("Replayed artwork");
            // Only time the update thread, including scheduled scans but excluding the frame delay.
            // Re-saving identical bytes with a new timestamp must not upload or emit a result.
            File.SetLastWriteTimeUtc(hero, System.DateTime.UnixEpoch.AddDays(17000));
            long duration = 0, allocation = GC.GetAllocatedBytesForCurrentThread();
            const int ticks = 120;
            for (int i = 0; i < ticks; i++)
            {
                Thread.Sleep(16);
                long start = Stopwatch.GetTimestamp();
                if (watch.Pump(Environment.TickCount64, replace, current)) throw new Exception("Unexpected idle edit");
                duration += Stopwatch.GetTimestamp() - start;
            }
            allocation = GC.GetAllocatedBytesForCurrentThread() - allocation;
            double micros = 1e6 * duration / Stopwatch.Frequency / ticks;
            int before = device.ImageUploads;
            Copy("blue.png", hero);
            double longest = 0;
            while (Results == 0 && timer.Elapsed.TotalSeconds < 35)
            {
                Thread.Sleep(1);
                long start = Stopwatch.GetTimestamp();
                watch.Pump(Environment.TickCount64, replace, current);
                longest = Math.Max(longest, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
            int uploads = device.ImageUploads - before;
            if (Results != 1 || FailedEdit || device.TextureCount != 51 || uploads != 1)
                throw new Exception($"Expected one of 50 uploads, got {uploads}, {device.TextureCount} textures");
            if (game != host.Game || hash != game.StateHash() || watch.Recording != tape || !inputs.SequenceEqual(tape.Segments))
                throw new Exception("Image change altered the game or recording");
            File.WriteAllText(PathOf("measure.txt"), FormattableString.Invariant(
                $"50 x 1024x1024, uploads={uploads}, max Pump={longest:F3} ms, idle {ticks} ticks={micros:F3} us/tick, {(double)allocation/ticks:F2} B/tick"));
        }
        void Pixel(bool blue)
        {
            var frame = Field<Frame2D>(host, "frame");
            if (!host.Surface.Present(frame, true, out var pixels) || pixels == null)
                throw new Exception("Missing image frame");
            foreach (int x in new[] { 148, 180 })
            {
                float scale = Math.Min(pixels.Width / 800f, pixels.Height / 450f);
                int px = (int)(pixels.Width / 2f + (x - 400) * scale);
                int py = (int)(pixels.Height / 2f + (16 - 225) * scale);
                int at = 4 * (py * pixels.Width + px);
                if (pixels.Rgba[at + (blue ? 2 : 1)] != 255 || pixels.Rgba[at + (blue ? 1 : 2)] != 0)
                    throw new Exception($"Wrong texture after edit {phase}, {x}, {pixels.Width}x{pixels.Height}, {Convert.ToHexString(pixels.Rgba.AsSpan(at, 4))}");
            }
        }
        host.NextFrame = () =>
        {
            if (timer.Elapsed.TotalSeconds > 80) throw new Exception($"Image timeout at {phase}, results {Results}");
            Event focus = new() { Type = (uint)EventType.WindowFocusGained };
            PushEvent(ref focus);
            if (host.Game.Tick == 0) key(Keycode.D, true);
            if (host.Game.Tick < 20) return TimeSpan.FromTicks(166667);
            if (host.Game.Tick != 20) throw new Exception("Art edit advanced time");
            if (Results < phase) return TimeSpan.Zero;
            if (Results != phase) throw new Exception("Repeated result");
            int count = phase < 6 ? 51 : phase == 7 ? 3 : 2;
            if (host.Surface.Renderer.TextureCount != count) throw new Exception($"Leaked texture at {phase}");
            Pixel(phase != 0 && (phase < 8 || phase % 2 == 0));
            switch (phase++)
            {
                case 0:
                    key(Keycode.D, false);
                    Measure();
                    break;
                case 1: File.WriteAllBytes(hero, [137, 80, 78]); break;
                case 2: File.WriteAllText(list, "{"); break;
                case 3: Copy("small.png", hero); Copy("no-clip.json", list); break;
                case 4: Copy("green.png", hero); Copy("collision.json", list); break;
                case 5: Copy("small.png", hero); Copy("removed.json", list); break;
                case 6: Copy("added.json", list); break;
                case 7: Copy("removed.json", list); break;
                case 8:
                    host.Surface.Invalidate();
                    Pixel(true);
                    goto default;
                default:
                    int swaps = Results - 8;
                    if (swaps is 10 or 50 or 100)
                    {
                        long managed = GC.GetTotalMemory(true);
                        if (swaps == 10) baseline = managed;
                        File.AppendAllText(PathOf("measure.txt"), $", {swaps} swaps={managed} B/{count} textures");
                        if (managed - baseline > 8 * 1024 * 1024) throw new Exception("Unbounded retained image data");
                    }
                    if (swaps == 100)
                    {
                        key(Keycode.Escape, true);
                        return TimeSpan.FromTicks(166667);
                    }
                    Copy(swaps % 2 == 0 ? "green.png" : "small.png", hero);
                    break;
            }
            return TimeSpan.Zero;
        };
    }
}
