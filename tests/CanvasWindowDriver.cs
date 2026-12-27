// Compiled only into the expanding shop. Capture the frames actually submitted by Play.
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;
using static SDL3.SDL;

internal static class CanvasWindowDriver
{
    private static readonly Order[]? Recorded = Environment.GetEnvironmentVariable("SHOP_REPLAY") is { } path
        ? Replay<Order>.Read(path).Inputs.SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray() : null;

    public static Order Resolve(Shop game, Order input) => Recorded == null ? input : Recorded[game.Tick];

    public static WindowCommand<Shop, Order> Connect(WindowCommand<Shop, Order> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<Shop, Order>)command.Open(game, sync, warn);
            var window = host.Surface.Handle;
            FramePixels? shown = null;
            host.Captured = pixels => shown = pixels;

            static void Send(Event ev)
            {
                if (!PushEvent(ref ev)) throw new Exception(GetError());
            }
            void Resize(int w, int h)
            {
                if (!SetWindowSize(window, w, h)) throw new Exception(GetError());
                SyncWindow(window);
                shown = null;
            }
            void Save(string label)
            {
                var p = shown!;
                File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, $"{label}-{p.Width}x{p.Height}.rgba"), p.Rgba);
            }
            void Mouse(bool down, bool confirm = false)
            {
                GetWindowSize(window, out int w, out int h);
                var view = new CanvasExpansion(new(800, 450)).Fit(new(shown!.Width, shown.Height));
                int x = view.Canvas.Width / 2 + (confirm ? -116 : -126);
                int y = view.Canvas.Height / 2 + (confirm ? 101 : -44);
                Send(new Event { Button = new()
                {
                    Type = down ? EventType.MouseButtonDown : EventType.MouseButtonUp,
                    Button = ButtonLeft, Down = down,
                    X = (float)x * w / view.Canvas.Width, Y = (float)y * h / view.Canvas.Height
                }});
            }
            static TimeSpan Ticks(int n) => TimeSpan.FromTicks(166667 * n);
            IEnumerable<TimeSpan> Steps()
            {
                if (Recorded != null)
                {
                    Resize(630, 470);
                    while (shown == null) yield return TimeSpan.Zero;
                    for (int i = 0; i < Recorded.Length; ++i) yield return Ticks(1);
                    yield break;
                }
                Resize(925, 355);
                while (shown == null) yield return TimeSpan.Zero;
                Save("wide");
                Resize(381, 605);
                while (shown == null) yield return TimeSpan.Zero;
                Save("tall");

                // Fullscreen needs a window manager and runs in WindowProbe.
                if (!MinimizeWindow(window)) throw new Exception(GetError());
                Send(new Event { Type = (uint)EventType.WindowMinimized });
                yield return Ticks(1);
                if (game.Tick != 0 || !RestoreWindow(window)) throw new Exception("Minimize/restore failed");
                SyncWindow(window);
                Send(new Event { Type = (uint)EventType.WindowRestored });
                Send(new Event { Type = (uint)EventType.RenderDeviceLost });
                Resize(925, 355);
                while (shown == null) yield return TimeSpan.Zero;
                Save("recovered");

                yield return Ticks(8);
                Mouse(true);
                yield return TimeSpan.Zero;
                Resize(381, 605);
                while (shown == null) yield return TimeSpan.Zero;
                Mouse(false);
                yield return Ticks(1);
                if (game.Money.Asking) throw new Exception("Held button survived resize");

                // The clicks precede the resize in the queue, even if SDL already knows the new size.
                Mouse(true);
                Mouse(false);
                Resize(925, 355);
                yield return Ticks(1);
                while (shown == null) yield return TimeSpan.Zero;
                if (!game.Money.Asking) throw new Exception("Completed click lost on resize");
                Mouse(true, confirm: true);
                Mouse(false, confirm: true);
                yield return Ticks(1);
            }

            var steps = Steps().GetEnumerator();
            int frames = 0;
            host.NextFrame = () =>
            {
                if (++frames > 200) throw new Exception("No visible frame");
                bool next = steps.MoveNext();
                Send(new Event { Type = (uint)(next ? EventType.WindowFocusGained : EventType.Quit) });
                return next ? steps.Current : TimeSpan.Zero;
            };
            return host;
        }};
}
