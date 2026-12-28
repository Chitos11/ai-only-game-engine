using System.Drawing;
using System.Runtime.InteropServices;
using Engine.Cli;
using Engine.Core;
using static SDL3.SDL;

namespace Engine.Gpu;

internal sealed partial class SdlWindow<TGame, TInput>
    where TGame : Simulation<TInput> where TInput : struct
{
    UiElement? editor;
    bool submitAfterCommit;
    string? pendingEcho;
    Rectangle? lastArea;

    void SyncEditor()
    {
        var target = focused && !minimized ? Ui?.Layout.Editing : null;
        var finished = Ui?.Layout.TakeFinishedComposition();
        if (target == editor && finished == null) return;
        if (finished != null) pendingEcho = finished;
        submitAfterCommit = false;
        lastArea = null;
        if (editor != null)
        {
            // Clear cancels on Windows but is a no-op on X11 and Wayland.
            // Stop/start resets the input context even for a same-field click.
            ClearComposition(Surface.Handle);
            StopTextInput(Surface.Handle);
        }
        editor = target;
        if (editor == null) return;
        input.ReleaseKeyboard();
        if (!StartTextInput(Surface.Handle)) throw new InvalidOperationException(GetError());
    }

    void TextEvent(Event ev)
    {
        if ((EventType)ev.Type == EventType.TextEditing)
        {
            if (editor?.Input is not { } field) return;
            field.Compose(Marshal.PtrToStringUTF8(ev.Edit.Text) ?? "", ev.Edit.Start);
            if (field.Composing)
            {
                // Preedit replaces the selected span on screen. A drag must no
                // longer hit-test that shorter display against the old draft.
                Ui!.Layout.CancelHold();
                submitAfterCommit = false;
                pendingEcho = null;
            }
            return;
        }
        // A backend may deliver the text we just committed, even after an empty
        // editing event. Consume only the next matching commit before new input.
        var echo = pendingEcho;
        pendingEcho = null;
        if (editor == null || Marshal.PtrToStringUTF8(ev.Text.Text) is not { Length: > 0 } text) return;
        if (echo != null && (echo == text || TextField.Clean(echo) == TextField.Clean(text))) return;
        editor.Input!.Insert(text);
        if (submitAfterCommit)
        {
            submitAfterCommit = false;
            Ui!.Layout.Confirm();
            SyncEditor();
        }
    }

    void EditKey(KeyboardEvent key)
    {
        var field = editor!.Input!;
        bool shift = (key.Mod & Keymod.Shift) != 0;
        if (key.Key is Keycode.Return or Keycode.KpEnter)
        {
            if (key.Repeat) return;
            // A forwarded Return must wait for the IME's actual choice of text.
            if (field.Composing) submitAfterCommit = true;
            else { Ui!.Layout.Confirm(); SyncEditor(); }
            return;
        }
        if (key.Key == Keycode.Escape)
        {
            if (!key.Repeat) { Ui!.Layout.EndEdit(discard: true); SyncEditor(); }
            return;
        }
        if (field.Composing) return;
        if ((key.Mod & Keymod.Ctrl) != 0)
        {
            if (key.Repeat || (key.Mod & Keymod.Alt) != 0) return;
            var shortcut = SdlControls.Keys.GetValueOrDefault(key.Key);
            switch (shortcut)
            {
                case "A": field.SelectAll(); break;
                case "C":
                case "X":
                    if (field.Left != field.Right && SetClipboardText(field.Selected) && shortcut == "X")
                        field.Delete(false);
                    break;
                case "V": field.Insert(GetClipboardText() ?? ""); break;
            }
            return;
        }
        switch (key.Key)
        {
            case Keycode.Left: field.Move(-1, shift); break;
            case Keycode.Right: field.Move(1, shift); break;
            case Keycode.Home: field.Select(0, shift); break;
            case Keycode.End: field.Select(field.Count, shift); break;
            case Keycode.Backspace: field.Delete(true); break;
            case Keycode.Delete: field.Delete(false); break;
        }
    }

    void UpdateInputArea()
    {
        if (editor?.Input is not { } field) return;
        GetWindowSize(Surface.Handle, out int w, out int h);
        GetWindowSizeInPixels(Surface.Handle, out int pw, out int ph);
        if (w <= 0 || h <= 0 || pw <= 0 || ph <= 0) return;
        float scale = Math.Min((float)pw / frame.Width, (float)ph / frame.Height);
        var view = presented?.Viewport ?? new RectangleF((pw - frame.Width * scale) / 2, (ph - frame.Height * scale) / 2,
            frame.Width * scale, frame.Height * scale);
        int X(int x) => (int)MathF.Round((view.X + x * (view.Width / frame.Width)) * w / pw);
        int Y(int y) => (int)MathF.Round((view.Y + y * (view.Height / frame.Height)) * h / ph);
        var c = field.Caret;
        int left = X(c.Left), top = Y(c.Top);
        var area = new Rectangle(left, top, Math.Max(1, X(c.Right) - left), Math.Max(1, Y(c.Bottom) - top));
        if (lastArea == area) return;
        var rect = new Rect { X = area.X, Y = area.Y, W = area.Width, H = area.Height };
        if (!SetTextInputArea(Surface.Handle, in rect, 0)) throw new InvalidOperationException(GetError());
        lastArea = area;
    }
}
