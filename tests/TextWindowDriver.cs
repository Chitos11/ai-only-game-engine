// Compiled into the guide's starter only. Capture the submitted swapchain frames before quitting.
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;
using Starter;
using static SDL3.SDL;

internal static class TextWindowDriver
{
    public static WindowCommand<Demo, Input> Connect(WindowCommand<Demo, Input> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<Demo, Input>)command.Open(game, sync, warn);
            var window = host.Surface.Handle;
            SetWindowBordered(window, false);
            FramePixels? captured = null;
            host.Captured = pixels => captured = pixels;
            IEnumerable<TimeSpan> Steps()
            {
                foreach (var (width, height) in new[] { (1920, 1080), (1080, 1920) })
                {
                    GetWindowSize(window, out int w, out int h);
                    GetWindowSizeInPixels(window, out int pw, out int ph);
                    if (!SetWindowSize(window, width * w / pw, height * h / ph)) throw new Exception(GetError());
                    SyncWindow(window);
                    captured = null;
                    while (captured == null || captured.Width != width || captured.Height != height)
                        yield return TimeSpan.Zero;
                    // Show the actual multi-line correction, just as --reveal does.
                    GetWindowSize(window, out w, out h);
                    WarpMouseInWindow(window, 20, 20);
                    var wheel = new Event { Wheel = new()
                    {
                        Type = EventType.MouseWheel, WindowID = GetWindowID(window),
                        MouseX = w / 2f, MouseY = h / 2f, Y = -60, IntegerY = -60
                    }};
                    if (!PushEvent(ref wheel)) throw new Exception(GetError());
                    captured = null;
                    while (captured == null) yield return TimeSpan.Zero;
                    if (captured.TruncatedLines != 0) throw new Exception("Wrapped label truncated");
                    File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, $"{width}x{height}.rgba"), captured.Rgba);
                }
            }
            var steps = Steps().GetEnumerator();
            int frames = 0;
            host.NextFrame = () =>
            {
                if (++frames > 100) throw new Exception($"Unexpected drawable {captured?.Width}x{captured?.Height}");
                bool next = steps.MoveNext();
                var ev = new Event { Type = (uint)(next ? EventType.WindowFocusGained : EventType.Quit) };
                if (!PushEvent(ref ev)) throw new Exception(GetError());
                return next ? steps.Current : TimeSpan.Zero;
            };
            return host;
        }};
}
