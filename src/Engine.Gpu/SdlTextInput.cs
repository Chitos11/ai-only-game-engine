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
    bool submitAfterCommit, committed;
    Rectangle? lastArea;

    void SyncEditor()
    {
        var target = focused && !minimized ? Ui?.Layout.Editing : null;
        if (target == editor) return;
        submitAfterCommit = committed = false;
        lastArea = null;
        if (editor != null)
        {
            editor.Input!.Compose("");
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
        if (editor?.Input is not { } field) return;
        if ((EventType)ev.Type == EventType.TextEditing)
        {
            field.Compose(Marshal.PtrToStringUTF8(ev.Edit.Text) ?? "", ev.Edit.Start);
            if (field.Composing) submitAfterCommit = false;
            return;
        }
        // The event owns its UTF-8 pointer until SDL pumps the next event. Copy now.
        if (Marshal.PtrToStringUTF8(ev.Text.Text) is { Length: > 0 } text)
        {
            field.Insert(text);
            committed = true;
        }
    }

    void EditKey(KeyboardEvent key)
    {
        var field = editor!.Input!;
        bool shift = (key.Mod & Keymod.Shift) != 0;
        if (key.Key is Keycode.Return or Keycode.KpEnter)
        {
            if (key.Repeat) return;
            // Only a forwarded Return requests submission. Never append the preedit:
            // some backends clear it before the commit, others send the commit first.
            if (field.Composing) { submitAfterCommit = true; committed = false; }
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
            if (key.Repeat) return;
            switch (key.Key)
            {
                case Keycode.A: field.SelectAll(); break;
                case Keycode.C:
                case Keycode.X:
                    if (field.Left != field.Right && SetClipboardText(field.Selected) && key.Key == Keycode.X)
                        field.Delete(false);
                    break;
                case Keycode.V: field.Insert(GetClipboardText() ?? ""); break;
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
