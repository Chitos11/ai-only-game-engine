// Inject the events supplied by a platform IME. A real IME and candidate popup need a person.
using System.Runtime.InteropServices;
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;
using static SDL3.SDL;

internal static class InputWindowDriver
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    private static void Send(Event ev)
    {
        if (!PushEvent(ref ev)) throw new Exception(GetError());
    }

    private static void Key(Keycode key, bool down = true, Keymod mod = 0, bool repeat = false) =>
        Send(new Event { Key = new()
        {
            Type = down ? EventType.KeyDown : EventType.KeyUp, Key = key,
            Down = down, Mod = mod, Repeat = repeat
        }});

    private static void Tap(Keycode key, Keymod mod = 0)
    {
        Key(key, mod: mod);
        Key(key, false);
    }

    public static WindowCommand<FormGame, Entry> Connect(WindowCommand<FormGame, Entry> command) =>
        command with { Open = (game, sync, warn) =>
        {
            var host = (SdlWindow<FormGame, Entry>)command.Open(game, sync, warn);
            var window = host.Surface.Handle;
            SetWindowBordered(window, false);
            FramePixels? shown = null;
            host.Captured = pixels => shown = pixels;
            var strings = new List<nint>();
            void Text(string value, bool editing = false)
            {
                var ptr = Marshal.StringToCoTaskMemUTF8(value);
                strings.Add(ptr);
                var ev = new Event { Type = (uint)(editing ? EventType.TextEditing : EventType.TextInput) };
                if (editing)
                {
                    ev.Edit.Start = value.Length;
                    ev.Edit.Text = ptr;
                }
                else ev.Text.Text = ptr;
                Send(ev);
            }

            void Click(bool outside = false)
            {
                GetWindowSize(window, out int w, out int h);
                foreach (bool down in new[] { true, false })
                    Send(new Event { Button = new()
                    {
                        Type = down ? EventType.MouseButtonDown : EventType.MouseButtonUp,
                        Down = down, Button = ButtonLeft, X = outside ? 20 : 310f * w / 800, Y = 165f * h / 450
                    }});
            }

            // Compare the actual cyan pixels in the submitted frame with SDL's logical window area.
            void CheckArea(UiElement item, int index)
            {
                var image = shown!;
                GetWindowSize(window, out int w, out int h);
                var canvas = new CanvasExpansion(new(800, 450)).Fit(new(image.Width, image.Height)).Canvas;
                int left = image.Width, right = 0, top = image.Height, bottom = 0;
                for (int y = 0; y < image.Height; y++)
                for (int x = 0; x < image.Width; x++)
                {
                    int i = (y * image.Width + x) * 4;
                    if (image.Rgba[i] != 0 || image.Rgba[i + 1] != 255 || image.Rgba[i + 2] != 255) continue;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x + 1);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y + 1);
                }
                Check(left < right && top < bottom && item.Input!.Cursor == index &&
                    item.Bounds.Contains(item.Input.Caret), $"Invisible caret at {index}");
                if (!GetTextInputArea(window, out var area, out int offset)) throw new Exception(GetError());
                bool X(int actual, int pixel) => Math.Abs(actual - (double)pixel * w / image.Width) <= 1;
                bool Y(int actual, int pixel) => Math.Abs(actual - (double)pixel * h / image.Height) <= 1;
                Check(offset == 0 && X(area.X, left) && X(area.X + area.W, right) &&
                    Y(area.Y, top) && Y(area.Y + area.H, bottom) &&
                    left >= (double)item.Bounds.Left * image.Width / canvas.Width - 1 &&
                    right <= (double)item.Bounds.Right * image.Width / canvas.Width + 1,
                    $"Area {area.X},{area.Y} {area.W}x{area.H} vs pixels {left},{top}..{right},{bottom}");
            }

            IEnumerable<TimeSpan> Steps()
            {
                var tick = TimeSpan.FromTicks(166667);
                var idle = TimeSpan.Zero;
                WarpMouseInWindow(window, 20, 20);
                while (shown == null) yield return idle;
                var ui = Program.Screen!;
                var item = ui["name"];
                var field = item.Input!;
                Check(!TextInputActive(window) && item.Focused, "Editor active before confirm");
                // Exercise a complete submission and restart before recording the IME round.
                string initial = game.StateHash();
                Click();
                Text("r");
                Key(Keycode.Return);
                yield return tick;
                Key(Keycode.Return, repeat: true);
                Key(Keycode.Return);
                yield return tick;
                Check(game.Order.Name == "r" && !TextInputActive(window), "Held Enter reopened field");
                Key(Keycode.Return, false);
                Click();
                Text("!");
                Click(outside: true);
                yield return tick;
                Check(field.Draft == "r!" && !TextInputActive(window), "Click away");
                Tap(Keycode.R);
                yield return tick;
                Check(host.Game != game && host.Game.StateHash() == initial && field.Draft == null, "Restart");
                game = host.Game;
                Tap(Keycode.Return);
                yield return tick;
                Check(TextInputActive(window) && ui.Editing == item, "Confirm did not focus the input");
                Text("discard");
                Key(Keycode.Escape);
                yield return tick;
                Check(!TextInputActive(window) && field.Draft == null, "Escape did not discard");
                Key(Keycode.Escape, repeat: true);
                Key(Keycode.Escape);
                yield return tick;
                Key(Keycode.Escape, false);
                Key(Keycode.D);
                Click();
                Tap(Keycode.R);
                Tap(Keycode.Down);
                Tap(Keycode.Left);
                yield return tick;
                Check(host.Game == game && game.Order.Moves == 0 && ui.Editing == item, "Leaked keyboard action");
                Key(Keycode.D, false);
                Tap(Keycode.D);
                Text("abc");
                Tap(Keycode.Left, Keymod.Shift);
                Tap(Keycode.X, Keymod.Ctrl);
                yield return tick;
                Check(field.Draft == "ab" && GetClipboardText() == "c", "Cut");
                Tap(Keycode.V, Keymod.Ctrl);
                Tap(Keycode.Home);
                Tap(Keycode.Delete);
                Tap(Keycode.A, Keymod.Ctrl);
                Tap(Keycode.C, Keymod.Ctrl);
                Tap(Keycode.Backspace);
                yield return idle;
                Check(GetClipboardText() == "bc" && field.Draft == "", "Paste or copy");
                foreach (string part in new[] { "ㅎ", "하", "한" })
                {
                    Text(part, true);
                    yield return idle;
                    Check(field.Draft == "" && field.Display == part, "Preedit leaked to draft");
                }
                Text("", true);
                Text("한");
                foreach (string part in new[] { "ㄱ", "그", "글" })
                {
                    Text(part, true);
                    Tap(Keycode.Backspace);
                    Tap(Keycode.Left);
                    yield return idle;
                    Check(field.Draft == "한" && field.Display == "한" + part && field.Cursor == 1, "Composition");
                }
                // An Enter consumed by the IME delivers a commit without a Return key.
                Text("글");
                Text("", true);
                yield return tick;
                Check(field.Draft == "한글" && !field.Composing && game.Order.Name == "", "IME consumed Enter");
                Tap(Keycode.Left);
                Text("かな", true);
                yield return idle;
                Check(field.Display == "한かな글" && field.Draft == "한글", "Middle preedit");
                Text("名前");
                yield return idle;
                Check(field.Draft == "한名前글" && field.Cursor == 3, "Multiple committed characters");
                Text("ㄴ", true);
                Send(new Event { Type = (uint)EventType.WindowFocusLost });
                yield return idle;
                Check(field.Draft == "한名前글" && !field.Composing && !TextInputActive(window), "Blur");
                yield return idle;
                Check(TextInputActive(window), "Restore editing");
                Tap(Keycode.A, Keymod.Ctrl);
                Text(new string('한', 40));
                foreach (var (width, height) in new[] { (800, 450), (1080, 1920), (1920, 1080) })
                {
                    GetWindowSize(window, out int w, out int h);
                    GetWindowSizeInPixels(window, out int pw, out int ph);
                    if (!SetWindowSize(window, width * w / pw, height * h / ph)) throw new Exception(GetError());
                    SyncWindow(window);
                    Tap(Keycode.Home);
                    shown = null;
                    while (shown == null || shown.Width != width || shown.Height != height) yield return idle;
                    CheckArea(item, 0);
                    Key(Keycode.Right);
                    for (int i = 1; i < 20; i++) Key(Keycode.Right, repeat: true);
                    Key(Keycode.Right, false);
                    shown = null;
                    while (shown == null) yield return idle;
                    CheckArea(item, 20);
                    Tap(Keycode.End);
                    shown = null;
                    while (shown == null) yield return idle;
                    CheckArea(item, 40);
                }

                Tap(Keycode.A, Keymod.Ctrl);
                Text("한글");
                shown = null;
                while (shown == null) yield return idle;
                Check(field.Draft == "한글" && game.Order.Moves == 0 && game.Order.Name == "", "Draft");
                File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "editing.rgba"), shown.Rgba);
                Tap(Keycode.Backspace);
                Text("글", true);
                Key(Keycode.Return);
                yield return idle;
                Check(field.Draft == "한" && ui.Editing == item, "Submitted before commit");
                Text("", true);
                Text("글");
                yield return tick;
                Check(game.Order.Name == "한글" && field.Draft == null && !TextInputActive(window), "Forwarded Enter");
                Key(Keycode.Return, false);
            }

            var steps = Steps().GetEnumerator();
            int frames = 0;
            host.NextFrame = () =>
            {
                if (++frames > 150) throw new Exception("No visible editing frame");
                foreach (nint ptr in strings) Marshal.FreeCoTaskMem(ptr);
                strings.Clear();
                Send(new Event { Type = (uint)EventType.WindowFocusGained });
                bool next = steps.MoveNext();
                if (!next) Send(new Event { Type = (uint)EventType.Quit });
                return next ? steps.Current : TimeSpan.Zero;
            };
            return host;
        }};
}
