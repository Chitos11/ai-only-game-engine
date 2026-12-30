using System.Drawing;

namespace Engine.Cli;

public sealed partial class UiLayout
{
    private UiElement? focused, hovered, held;
    internal string? FocusedName => focused?.Name;
    internal readonly record struct Activation(UiElement Target, UiElement? Field, string? Value);
    private readonly Queue<Activation> pending = new();
    internal UiElement? Editing { get; private set; }
    private readonly Stack<(UiElement Blocker, UiElement? Opener)> dialogs = new();
    private readonly List<Rectangle> exposed = [];

    internal int TargetChecks { get; private set; }

    private void UpdateTargets()
    {
        TargetChecks = 0;
        int blocker = -1;
        for (int i = elements.Count - 1; i >= 0; --i)
        {
            var item = elements[i];
            TargetChecks++;
            bool clipped = item.VisibleBounds.Width <= 0 || item.VisibleBounds.Height <= 0;
            item.Reason = item.BindingReason ?? (!item.Interactive ? "notButton" : blocker >= 0 ? "blocked" :
                clipped ? item.Row == null ? "offscreen" : "scrolledOut" : Covered(i) ? "covered" : null);
            // A disabled list button is browsable, but still cannot be activated or bypass a modal.
            item.CanFocus = item.CanPress || item is { Row: not null, Kind: "button", Reason: "disabled" } &&
                blocker < 0 && !clipped && !Covered(i);
            if (item.CanFocus && item.Row != null) item.Row.List.HasFocusTarget = true;
            if (blocker < 0 && item.Visible && item.Blocks) blocker = i;
        }
        if (Editing is { CanPress: false }) EndEdit();
        if (held is { CanPress: false }) Release();
        if (hovered is { CanPress: false }) Hover(null);
        UpdateFocus(blocker);
        // A button made unavailable even briefly must lose any buffered presses.
        for (int n = pending.Count; n > 0; --n)
        {
            var target = pending.Dequeue();
            if (target.Target.CanPress && target.Field is not { CanPress: false }) pending.Enqueue(target);
        }
    }

    private void UpdateFocus(int blocker)
    {
        // The last visible blocker in paint order is on top. A single bind can close several.
        var target = focused;
        while (dialogs.TryPeek(out var dialog) &&
            (!dialog.Blocker.Visible || elements.IndexOf(dialog.Blocker) > blocker))
            target = dialogs.Pop().Opener;
        if (blocker >= 0 && (!dialogs.TryPeek(out var top) || top.Blocker != elements[blocker]))
            dialogs.Push((elements[blocker], target));

        // Outside lists a disabled button can only keep an existing focus.
        if (target?.CanFocus != true)
        {
            int index = target == null ? -1 : elements.IndexOf(target);
            if (target?.Reason != "disabled" || target.Row != null || index <= blocker)
                target = NearestRow(target) ?? NearbyButton(target is { Visible: false } ? index : blocker, blocker);
        }
        if (target != focused) Focus(target);
    }

    private UiElement? NearestRow(UiElement? target)
    {
        if (target?.Row is not { } row) return null;
        var list = row.List;
        int index = list.Keys.Nearest(row.Order, row.Index);
        UiElement? best = null;
        foreach (var item in elements)
        {
            if (!item.CanFocus || item.Row?.List != list) continue;
            if (best == null || Math.Abs(item.Row.Index - index) < Math.Abs(best.Row!.Index - index) ||
                Math.Abs(item.Row.Index - index) == Math.Abs(best.Row!.Index - index) && item.Field == target.Field)
                best = item;
        }
        return best;
    }

    private UiElement? NearbyButton(int index, int blocker)
    {
        for (int i = index + 1; i < elements.Count; ++i)
            if (elements[i].CanFocus) return elements[i];
        for (int i = index - 1; i > blocker; --i)
            if (elements[i].CanFocus) return elements[i];
        return null;
    }

    // Subtract later buttons from the visible part. Two adjacent buttons can cover a third
    // even though neither contains it. Disabled buttons absorb hits too.
    private bool Covered(int index)
    {
        exposed.Clear();
        var button = elements[index];
        exposed.Add(button.VisibleBounds);
        for (int i = index + 1; i < elements.Count; ++i)
        {
            // Distinct slots of the same list have disjoint clips.
            if (button.Row is { } row && i == row.End && i < row.List.End)
            {
                i = row.List.End - 1;
                continue;
            }
            var front = elements[i];
            TargetChecks++;
            if (!front.Visible || !front.Interactive || front.VisibleBounds.Width <= 0 ||
                front.VisibleBounds.Height <= 0 || !front.VisibleBounds.IntersectsWith(button.VisibleBounds)) continue;
            for (int j = exposed.Count - 1; j >= 0; --j)
            {
                Rectangle r = exposed[j], cut = Rectangle.Intersect(r, front.VisibleBounds);
                if (cut.Width <= 0 || cut.Height <= 0) continue;
                exposed.RemoveAt(j);
                if (cut.Top > r.Top) exposed.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, cut.Top));
                if (cut.Bottom < r.Bottom) exposed.Add(Rectangle.FromLTRB(r.Left, cut.Bottom, r.Right, r.Bottom));
                if (cut.Left > r.Left) exposed.Add(Rectangle.FromLTRB(r.Left, cut.Top, cut.Left, cut.Bottom));
                if (cut.Right < r.Right) exposed.Add(Rectangle.FromLTRB(cut.Right, cut.Top, r.Right, cut.Bottom));
            }
            if (exposed.Count == 0) return true;
        }
        return false;
    }

    public UiElement? HitTest(PointF? point)
    {
        if (point is not { } p || !((RectangleF)screen).Contains(p)) return null;
        for (int i = elements.Count - 1; i >= 0; --i)
        {
            var item = elements[i];
            TargetChecks++;
            if (item.Visible && item.Interactive && ((RectangleF)item.VisibleBounds).Contains(p))
                return item.CanPress ? item : null;
        }
        return null;
    }

    public void Hover(PointF? point)
    {
        if (hovered != null) hovered.Hovered = false;
        hovered = HitTest(point);
        if (hovered != null) hovered.Hovered = true;
    }

    private void Focus(UiElement? item)
    {
        if (focused != null) focused.Focused = false;
        focused = item;
        if (focused != null) focused.Focused = true;
    }

    public void Navigate(string direction)
    {
        EndEdit();
        int step = direction is "left" or "up" ? -1 : 1;
        if (focused == null)
        {
            // In a row larger than the viewport, even its first button may need scrolling.
            foreach (var list in Lists)
                if (AlongAxis(list, direction) && CanEnter(list) && NavigateRow(list, step, null)) return;
            return;
        }
        if (focused.Next.TryGetValue(direction, out var name) &&
            (focused.Row?.Find(name) ?? names[name]) is { CanFocus: true } linked)
        {
            Focus(linked);
            return;
        }
        var inside = focused.Row is { } row && AlongAxis(row.List, direction) ? row.List : null;
        if (inside != null && NavigateRow(inside, step, focused)) return;
        if (focused == null) return;
        var origin = focused.Row == null ? focused.Bounds : focused.VisibleBounds;
        UiElement? best = null;
        List<(UiList List, Int128 Distance)>? entries = null;
        // Doubled center distances can exceed Int64 on very thin expanded canvases.
        Int128 distance = Int128.MaxValue;
        foreach (var item in elements)
        {
            // A page with no focusable buttons has no button center to aim for.
            // Let its viewport compete with other targets, then enter from the near edge.
            Rectangle rect;
            if (item.List is { } list)
            {
                if (list == focused.Row?.List || list.HasFocusTarget || !CanEnter(list)) continue;
                rect = list.Viewport;
            }
            else
            {
                if (!item.CanFocus || item == focused || inside != null && item.Row?.List == inside) continue;
                rect = item.Row == null ? item.Bounds : item.VisibleBounds;
            }
            long dx = (rect.Left - (long)origin.Left) * 2 + rect.Width - origin.Width;
            long dy = (rect.Top - (long)origin.Top) * 2 + rect.Height - origin.Height;
            bool forward = direction switch
            {
                "left" => dx < 0, "right" => dx > 0, "up" => dy < 0, "down" => dy > 0,
                _ => throw new ArgumentException("Expected left, right, up or down.")
            };
            Int128 squared = (Int128)dx * dx + (Int128)dy * dy;
            if (!forward || squared >= distance) continue;
            if (item.List != null) (entries ??= []).Add((item.List, squared));
            else (best, distance) = (item, squared);
        }
        if (entries != null)
            foreach (var entry in entries.OrderBy(e => e.Distance))
                if (entry.Distance <= distance && NavigateRow(entry.List, step, focused)) return;
        if (best != null) Focus(best);
    }

    private bool CanEnter(UiList list) =>
        list.Viewport.Width > 0 && list.Viewport.Height > 0 &&
        (!dialogs.TryPeek(out var top) || list.End > elements.IndexOf(top.Blocker));

    private static bool AlongAxis(UiList list, string direction) => list.Owner.Horizontal
        ? direction is "left" or "right" : direction is "up" or "down";

    private bool NavigateRow(UiList list, int step, UiElement? current)
    {
        int start = current?.Row is { } row && row.List == list
            ? row.Index + step : step > 0 ? list.First : list.Stop - 1;
        long saved = list.Offset;
        int index;
        try
        {
            index = list.FindButtonRow(start, step);
            // Only entry from another control may reverse. The first scan included
            // the viewport, so the two ranges never probe the same key.
            if (index < 0 && current != null && current.Row?.List != list)
                index = list.FindButtonRow(step > 0 ? list.First - 1 : list.Stop, -step);
            if (index < 0) return false;
            if (list.Show(index, align: false)) ArrangeCanvas(screen.Size);
        }
        finally { list.EndSearch(); }
        UiElement? candidate = null;
        foreach (var item in elements)
        {
            if (item.Row?.List != list || item.Row.Index != index || item.Kind != "button" ||
                !item.CanFocus && item.Reason is not ("scrolledOut" or "disabled")) continue;
            if (candidate == null || item.CanFocus && !candidate.CanFocus) candidate = item;
            if (item.Field == current?.Field)
            {
                candidate = item;
                break;
            }
        }
        if (candidate != null && list.ShowField(candidate))
        {
            // Moving within an oversized slot reuses the bindings from this same key press.
            try { reuseRows = true; ArrangeCanvas(screen.Size); }
            finally { reuseRows = false; }
        }
        if (candidate is { CanFocus: true })
        {
            Focus(candidate);
            return true;
        }
        if (list.Move(saved))
        {
            ArrangeCanvas(screen.Size);
            Focus(current?.Row == null ? current : visibleFields.GetValueOrDefault(current.Name));
        }
        return false;
    }

    public void PointerDown(PointF? point)
    {
        Release();
        held = HitTest(point);
        // Finish at the old selection even when repositioning in the same field.
        EndEdit();
        if (held == null) return;
        held.Pressed = true;
        Focus(held);
        if (held.Input is { } field)
        {
            BeginEdit(held);
            field.Select(HitCharacter(held, point!.Value.X), false);
        }
    }

    public void PointerMove(PointF? point)
    {
        if (point is { } p && held?.Input is { } field && held == Editing)
            field.Select(HitCharacter(held, p.X), true);
    }

    public void PointerUp(PointF? point)
    {
        if (held?.Input != null) PointerMove(point);
        else if (held != null && held == HitTest(point)) Activate(held);
        Release();
    }

    private void Release()
    {
        if (held != null) held.Pressed = false;
        held = null;
    }

    internal void CancelHold()
    {
        Release();
        Hover(null);
    }

    public void Cancel()
    {
        CancelHold();
        pending.Clear();
    }

    public void Confirm()
    {
        if (focused is { CanPress: true }) Activate(focused);
    }

    internal void BeginEdit(UiElement item, string? initial = null)
    {
        if (Editing != item) EndEdit();
        item.Input!.Begin(initial);
        Editing = item;
        Focus(item);
    }

    // SDL also needs to reset its IME when the same field keeps keyboard focus.
    private string? finishedComposition;
    internal string? TakeFinishedComposition()
    {
        var text = finishedComposition;
        finishedComposition = null;
        return text;
    }

    internal void FinishComposition()
    {
        if (Editing?.Input is not { Composing: true } field) return;
        finishedComposition = field.Composition;
        field.Insert(finishedComposition);
    }

    internal void EndEdit(bool discard = false)
    {
        if (Editing?.Input is not { } field) return;
        if (discard) field.Discard();
        else FinishComposition();
        Editing = null;
    }

    internal void ResetInputs()
    {
        Cancel();
        EndEdit(discard: true);
        foreach (var item in Inputs) item.Input!.Discard();
    }

    private void Activate(UiElement target)
    {
        if (target.Input != null && target != Editing)
        {
            BeginEdit(target);
            return;
        }
        var field = target.Input == null ? target.Submit : target;
        if (field == null)
        {
            pending.Enqueue(new(target, null, null));
            return;
        }
        if (!field.CanPress) return;
        FinishComposition();
        var input = field.Input!;
        if (input.Check(input.Value, out var value) != null) return;
        // Capture the submitted value now. The game may change the binding before the next tick.
        pending.Enqueue(new(target, field, value));
        EndEdit();
        input.Discard();
        if (input.KeepEditing) BeginEdit(field, "");
    }

    internal bool TakeActivation(out Activation action) => pending.TryDequeue(out action);

    public UiElement? TakePress() => TakeActivation(out var action) ? action.Target : null;
}
