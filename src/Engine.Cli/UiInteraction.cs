using System.Drawing;

namespace Engine.Cli;

public sealed partial class UiLayout
{
    private UiElement? focused, hovered, held;
    private readonly Queue<UiElement> pending = new();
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
            item.Reason = !item.Visible ? "hidden" : item.Kind != "button" ? "notButton" :
                !item.Enabled ? "disabled" : blocker >= 0 ? "blocked" :
                item.VisibleBounds.Width <= 0 || item.VisibleBounds.Height <= 0
                    ? item.Row == null ? "offscreen" : "scrolledOut" : Covered(i) ? "covered" : null;
            if (blocker < 0 && item.Visible && item.Blocks) blocker = i;
        }
        if (held is { CanPress: false }) Release();
        if (hovered is { CanPress: false }) Hover(null);
        UpdateFocus(blocker);
        // A button made unavailable even briefly must lose any buffered presses.
        for (int n = pending.Count; n > 0; --n)
        {
            var target = pending.Dequeue();
            if (target.CanPress) pending.Enqueue(target);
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

        // Disabled buttons keep an existing focus, never acquire a new one. A modal still
        // takes precedence even when the button's reported rejection reason is disabled.
        if (target?.CanPress != true)
        {
            int index = target == null ? -1 : elements.IndexOf(target);
            if (target?.Reason != "disabled" || index <= blocker)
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
            if (!item.CanPress || item.Row?.List != list) continue;
            if (best == null || Math.Abs(item.Row.Index - index) < Math.Abs(best.Row!.Index - index) ||
                Math.Abs(item.Row.Index - index) == Math.Abs(best.Row!.Index - index) && item.Field == target.Field)
                best = item;
        }
        return best;
    }

    private UiElement? NearbyButton(int index, int blocker)
    {
        for (int i = index + 1; i < elements.Count; ++i)
            if (elements[i].CanPress) return elements[i];
        for (int i = index - 1; i > blocker; --i)
            if (elements[i].CanPress) return elements[i];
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
            if (!front.Visible || front.Kind != "button" || front.VisibleBounds.Width <= 0 ||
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
            if (item.Visible && item.Kind == "button" && ((RectangleF)item.VisibleBounds).Contains(p))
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
        int step = direction is "left" or "up" ? -1 : 1;
        if (focused == null)
        {
            // A page of disabled items can precede the first available button.
            foreach (var list in Lists)
            {
                if (!list.Owner.Visible || !list.Owner.Enabled || dialogs.Count > 0 ||
                    !AlongAxis(list, direction) || list.Length == 0) continue;
                int start = step > 0 ? list.First : list.Stop - 1;
                if (NavigateRows(list, start, step, null)) return;
            }
            return;
        }
        if (focused.Next.TryGetValue(direction, out var name) &&
            (focused.Row?.Find(name) ?? names[name]) is { CanPress: true } linked)
        {
            Focus(linked);
            return;
        }
        if (focused.Row is { } row && AlongAxis(row.List, direction) &&
            NavigateRows(row.List, row.Index + step, step, focused)) return;
        if (focused == null) return;
        var origin = focused.Row == null ? focused.Bounds : focused.VisibleBounds;
        UiElement? best = null;
        // Doubled center distances can exceed Int64 on very thin expanded canvases.
        Int128 distance = Int128.MaxValue;
        foreach (var item in elements)
        {
            if (!item.CanPress || item == focused) continue;
            var rect = item.Row == null ? item.Bounds : item.VisibleBounds;
            long dx = (rect.Left - (long)origin.Left) * 2 + rect.Width - origin.Width;
            long dy = (rect.Top - (long)origin.Top) * 2 + rect.Height - origin.Height;
            bool forward = direction switch
            {
                "left" => dx < 0, "right" => dx > 0, "up" => dy < 0, "down" => dy > 0,
                _ => throw new ArgumentException("Expected left, right, up or down.")
            };
            Int128 squared = (Int128)dx * dx + (Int128)dy * dy;
            if (forward && squared < distance) (best, distance) = (item, squared);
        }
        if (best != null) Focus(best);
    }

    private static bool AlongAxis(UiList list, string direction) => list.Owner.Horizontal
        ? direction is "left" or "right" : direction is "up" or "down";

    // Only navigation may look beyond the current page. Skip unavailable rows, and
    // restore the page if there is no target before looking outside the list.
    private bool NavigateRows(UiList list, int start, int step, UiElement? current)
    {
        long saved = list.Offset;
        for (int i = start; i >= 0 && i < list.Keys.Count; i += step)
        {
            if (list.Show(i, align: false)) ArrangeCanvas(screen.Size);
            UiElement? candidate = null;
            foreach (var item in elements)
            {
                if (item.Row?.List != list || item.Row.Index != i ||
                    !item.CanPress && item.Reason != "scrolledOut") continue;
                if (candidate == null || item.CanPress && !candidate.CanPress) candidate = item;
                if (item.Field == current?.Field)
                {
                    candidate = item;
                    break;
                }
            }
            if (candidate != null && list.ShowField(candidate)) ArrangeCanvas(screen.Size);
            if (candidate is { CanPress: true })
            {
                Focus(candidate);
                return true;
            }
        }
        if (list.Move(saved))
        {
            ArrangeCanvas(screen.Size);
            if (current != null) Focus(visibleFields.GetValueOrDefault(current.Name));
        }
        return false;
    }

    public void PointerDown(PointF? point)
    {
        Release();
        held = HitTest(point);
        if (held == null) return;
        held.Pressed = true;
        Focus(held);
    }

    public void PointerUp(PointF? point)
    {
        if (held != null && held == HitTest(point)) pending.Enqueue(held);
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
        if (focused is { CanPress: true }) pending.Enqueue(focused);
    }

    public UiElement? TakePress() => pending.TryDequeue(out var item) ? item : null;
}
