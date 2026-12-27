// This is compiled only into the disposable shop. Drive the actual SDL event queue.
using Engine.Cli;
using Engine.Gpu;
using static SDL3.SDL;

internal static class UiWindowDriver
{
    public static WindowCommand<Shop, Order> Connect(WindowCommand<Shop, Order> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<Shop, Order>)command.Open(game, sync, warn);
            static void Send(Event ev)
            {
                if (!PushEvent(ref ev)) throw new Exception(GetError());
            }
            static void Tap(Keycode key)
            {
                Send(new Event { Key = new() { Type = EventType.KeyDown, Key = key, Down = true } });
                Send(new Event { Key = new() { Type = EventType.KeyUp, Key = key } });
            }
            void Mouse(bool down, int x, int y)
            {
                GetWindowSize(host.Surface.Handle, out int width, out int height);
                float scale = Math.Min(width / 800f, height / 450f);
                Send(new Event { Button = new()
                {
                    Type = down ? EventType.MouseButtonDown : EventType.MouseButtonUp,
                    Button = ButtonLeft, Down = down,
                    X = width * .5f + (x - 400) * scale, Y = height * .5f + (y - 225) * scale
                }});
            }
            void Click(int x, int y) { Mouse(true, x, y); Mouse(false, x, y); }
            static TimeSpan Ticks(int n) => TimeSpan.FromTicks(166667 * n);
            int frame = 0;
            host.NextFrame = () =>
            {
                Send(new Event { Type = (uint)EventType.WindowFocusGained });
                switch (++frame)
                {
                    case 1: return Ticks(8);
                    case 2:
                        Mouse(true, 274, 181);
                        Send(new Event { Type = (uint)EventType.WindowFocusLost });
                        Send(new Event { Type = (uint)EventType.WindowFocusGained });
                        Mouse(false, 274, 181);
                        return TimeSpan.Zero;
                    case 3:
                        Mouse(true, 274, 181); Mouse(false, 2, 2);
                        Mouse(true, 2, 2); Mouse(false, 274, 181);
                        return TimeSpan.Zero;
                    case 4:
                        Click(526, 181); Click(526, 181);
                        return TimeSpan.Zero;
                    case 5:
                        Mouse(true, 274, 181);
                        return Ticks(2);
                    case 6:
                        Mouse(false, 274, 181);
                        return Ticks(1);
                    case 7:
                        Click(274, 181); // behind the dialog
                        Click(284, 326);
                        return Ticks(3);
                    case 8: return Ticks(4);
                    case 9: Tap(Keycode.Left); Tap(Keycode.Return); return Ticks(1);
                    case 10: return Ticks(1);
                    case 11: Tap(Keycode.Right); Tap(Keycode.Return); return Ticks(1);
                    case 12: Send(new Event { Type = (uint)EventType.Quit }); return TimeSpan.Zero;
                    default: throw new Exception("Window did not close.");
                }
            };
            return host;
        }};
}
