using System.Drawing;

namespace Engine.Cli;

public sealed partial class UiLayout
{
    private UiElement? focused, hovered, held;
    private readonly Queue<UiElement> pending = new();
    private readonly List<Rectangle> exposed = [];

    private void UpdateTargets()
    {
        bool blocked = false;
        for (int i = elements.Length - 1; i >= 0; --i)
        {
            var item = elements[i];
            item.Reason = !item.Visible ? "hidden" : item.Kind != "button" ? "notButton" :
                !item.Enabled ? "disabled" : blocked ? "blocked" :
                !screen.IntersectsWith(item.Bounds) || item.Bounds.Width == 0 || item.Bounds.Height == 0
                    ? "offscreen" : Covered(i) ? "covered" : null;
            if (item.Visible && item.Blocks) blocked = true;
        }
        if (held is { CanPress: false }) Release();
        if (hovered is { CanPress: false }) Hover(null);
        if (focused?.CanPress != true)
        {
            Focus(null);
            foreach (var item in elements)
                if (item.CanPress) { Focus(item); break; }
        }
        // A button made unavailable even briefly must lose any buffered presses.
        for (int n = pending.Count; n > 0; --n)
        {
            var target = pending.Dequeue();
            if (target.CanPress) pending.Enqueue(target);
        }
    }

    // Subtract later buttons from the visible part. Two adjacent buttons can cover a third
    // even though neither contains it. Disabled buttons absorb hits too.
    private bool Covered(int index)
    {
        exposed.Clear();
        exposed.Add(Rectangle.Intersect(screen, elements[index].Bounds));
        for (int i = index + 1; i < elements.Length; ++i)
        {
            var front = elements[i];
            if (!front.Visible || front.Kind != "button" || !front.Bounds.IntersectsWith(elements[index].Bounds)) continue;
            for (int j = exposed.Count - 1; j >= 0; --j)
            {
                Rectangle r = exposed[j], cut = Rectangle.Intersect(r, front.Bounds);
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
        for (int i = elements.Length - 1; i >= 0; --i)
        {
            var item = elements[i];
            if (item.Visible && item.Kind == "button" && ((RectangleF)item.Bounds).Contains(p))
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
        if (focused == null) return;
        if (focused.Next.TryGetValue(direction, out var name) && names[name].CanPress)
        {
            Focus(names[name]);
            return;
        }
        var origin = focused.Bounds;
        UiElement? best = null;
        long distance = long.MaxValue;
        foreach (var item in elements)
        {
            if (!item.CanPress || item == focused) continue;
            var rect = item.Bounds;
            long dx = (rect.Left - (long)origin.Left) * 2 + rect.Width - origin.Width;
            long dy = (rect.Top - (long)origin.Top) * 2 + rect.Height - origin.Height;
            bool forward = direction switch
            {
                "left" => dx < 0, "right" => dx > 0, "up" => dy < 0, "down" => dy > 0,
                _ => throw new ArgumentException("Expected left, right, up or down.")
            };
            long squared = dx * dx + dy * dy;
            if (forward && squared < distance) (best, distance) = (item, squared);
        }
        if (best != null) Focus(best);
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

    public void Cancel()
    {
        Release();
        Hover(null);
        pending.Clear();
    }

    public void Confirm()
    {
        if (focused is { CanPress: true }) pending.Enqueue(focused);
    }

    public UiElement? TakePress() => pending.TryDequeue(out var item) ? item : null;
}
