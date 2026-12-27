// Compiled into the list shop for window CI. Feed wheel events through SDL, then buy the last kit.
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;
using static SDL3.SDL;

internal static class ListWindowDriver
{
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
            void Wheel(int steps)
            {
                GetWindowSize(window, out int w, out int h);
                Send(new Event { Wheel = new()
                {
                    Type = EventType.MouseWheel, WindowID = GetWindowID(window),
                    MouseX = w / 2f, MouseY = h / 2f, Y = steps, IntegerY = steps
                }});
                shown = null;
            }
            void Save(string name)
            {
                var p = shown!;
                File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, $"{name}-{p.Width}x{p.Height}.rgba"), p.Rgba);
            }
            IEnumerable<TimeSpan> Steps()
            {
                if (!SetWindowSize(window, 800, 450)) throw new Exception(GetError());
                SyncWindow(window);
                WarpMouseInWindow(window, 20, 20);
                while (shown == null) yield return TimeSpan.Zero;
                Wheel(-3);
                while (shown == null) yield return TimeSpan.Zero;
                Save("middle");
                Wheel(-60);
                while (shown == null) yield return TimeSpan.Zero;
                Save("last");
                var size = new CanvasExpansion(new(800, 450)).Fit(new(shown.Width, shown.Height)).Canvas;
                GetWindowSize(window, out int w, out int h);
                float x = size.Width / 2 + 200;
                float y = (size.Height - size.Height * 8 / 10) / 2 + size.Height * 8 / 10 - 33;
                foreach (bool down in new[] { true, false })
                    Send(new Event { Button = new()
                    {
                        Type = down ? EventType.MouseButtonDown : EventType.MouseButtonUp,
                        Button = ButtonLeft, Down = down, X = x * w / size.Width, Y = y * h / size.Height
                    }});
                yield return TimeSpan.FromTicks(166667);
            }
            var steps = Steps().GetEnumerator();
            int frames = 0;
            host.NextFrame = () =>
            {
                if (++frames > 200) throw new Exception("No list capture");
                Send(new Event { Type = (uint)EventType.WindowFocusGained });
                if (steps.MoveNext()) return steps.Current;
                Send(new Event { Type = (uint)EventType.Quit });
                return TimeSpan.Zero;
            };
            return host;
        }};
}
