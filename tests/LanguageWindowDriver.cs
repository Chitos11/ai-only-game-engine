// Drive the documented market in a real SDL window. Capture the first English frame.
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;
using Starter;
using static SDL3.SDL;

internal static class LanguageWindowDriver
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
                GetWindowSize(window, out int w, out int h);
                GetWindowSizeInPixels(window, out int pw, out int ph);
                if (!SetWindowSize(window, 1920 * w / pw, 1080 * h / ph)) throw new Exception(GetError());
                SyncWindow(window);
                WarpMouseInWindow(window, 20, 20);
                while (captured is not { Width: 1920, Height: 1080 }) yield return TimeSpan.Zero;

                const string last = "stock/kit-50/price";
                var ui = Program.Screen!;
                ui.Reveal(last);
                if (ui.Language != "ja" || ui["title"].Text != "旅の店" || !ui["switch"].Focused)
                    throw new Exception("Initial language or focus");
                var bounds = ui[last].Bounds;
                var point = ui["switch"].Bounds.Location;
                ui.PointerDown(point);
                if (!ui["switch"].Pressed) throw new Exception("Expected held button");
                ui.ChangeLanguage("ko");
                ui.PointerUp(point);
                if (ui["switch"].Pressed || ui.TakePress() != null) throw new Exception("Old press survived");
                captured = null;
                while (captured == null) yield return TimeSpan.Zero;
                if (ui["title"].Text != "여행 상점" || !ui["switch"].Focused || ui[last].Bounds != bounds)
                    throw new Exception("Korean frame or focus changed");
                ui.Confirm(); // Let the game's window-only callback choose English on the next input tick.
                captured = null;
                do { yield return TimeSpan.FromMilliseconds(20); } while (captured == null);
                if (ui.Language != "en" || ui["title"].Text != "Travel shop" ||
                    !ui["switch"].Focused || !ui[last].Visible || ui[last].Bounds != bounds ||
                    !ui[last].Text.StartsWith("Final kit 50", StringComparison.Ordinal))
                    throw new Exception("English frame, focus or scroll changed");
                File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "english.rgba"), captured.Rgba);
            }
            var steps = Steps().GetEnumerator();
            int frames = 0;
            host.NextFrame = () =>
            {
                if (++frames > 100) throw new Exception("Could not capture market");
                bool next = steps.MoveNext();
                var ev = new Event { Type = (uint)(next ? EventType.WindowFocusGained : EventType.Quit) };
                if (!PushEvent(ref ev)) throw new Exception(GetError());
                return next ? steps.Current : TimeSpan.Zero;
            };
            return host;
        }};
}
