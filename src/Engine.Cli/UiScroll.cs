using System.Drawing;

namespace Engine.Cli;

public sealed partial class UiLayout
{
    public static string ItemName(string list, string key, string field) =>
        $"{Uri.EscapeDataString(list)}/{Uri.EscapeDataString(key)}/{Uri.EscapeDataString(field)}";

    private static (string List, string Key, string Field)? Parts(string name)
    {
        if (!name.Contains('/') || name.Split('/') is not [var list, var key, var field]) return null;
        list = Uri.UnescapeDataString(list);
        key = Uri.UnescapeDataString(key);
        field = Uri.UnescapeDataString(field);
        return ItemName(list, key, field) == name ? (list, key, field) : null;
    }

    private UiList ListByName(string name) => names.GetValueOrDefault(name)?.List ??
        throw new ArgumentException($"Expected a UI list named '{name}'.");

    public void BindList(string name, UiKeys keys, Action<UiRow> bind)
    {
        var list = ListByName(name);
        list.Source = keys;
        list.Bind = bind;
    }

    private (UiList List, string Key, string Field)? ListField(string name)
    {
        if (Parts(name) is not { } p || names.GetValueOrDefault(p.List)?.List is not { } list ||
            !list.Template.ContainsKey(p.Field)) return null;
        return (list, p.Key, p.Field);
    }

    private (UiList List, string Key, string Field, int Index)? Lookup(string name)
    {
        if (ListField(name) is not { } p) return null;
        int index = p.List.Keys.Find(p.Key);
        return index < 0 ? null : (p.List, p.Key, p.Field, index);
    }

    // A targeted query can bind one additional row without scrolling or changing the paint order.
    private UiElement? FindScrolledItem(string name)
    {
        if (Lookup(name) is not { } match) return null;
        var (list, key, field, index) = match;
        var row = new UiRow(list, key);
        row.Bind(index);
        // Resolve the same ancestor flags as Place, without adding the row to the screen.
        static void Inherit(UiElement node, UiElement parent)
        {
            node.Inherit(parent.Visible, parent.Enabled);
            foreach (var child in node.Children) Inherit(child, node);
        }
        Inherit(row.Root, list.Owner);
        var item = row.Find(field)!;
        item.Reason = item.BindingReason ?? "scrolledOut";
        item.Visible = false;
        return item;
    }

    public void Scroll(string name, int pixels)
    {
        var list = ListByName(name);
        if (list.Move(list.Offset + pixels)) ArrangeCanvas(screen.Size);
    }

    public void Reveal(string name)
    {
        var (list, _, _, index) = Lookup(name) ??
            throw new ArgumentException($"Unknown list item '{name}'. Use --reveal LIST/KEY/FIELD.");
        if (list.Show(index, align: true)) ArrangeCanvas(screen.Size);
        if (visibleFields.TryGetValue(name, out var item) && list.ShowField(item)) ArrangeCanvas(screen.Size);
    }

    public void Wheel(PointF? point, float x, float y)
    {
        if (point is not { } p || !float.IsFinite(x) || !float.IsFinite(y)) return;
        for (int i = elements.Count - 1; i >= 0; --i)
        {
            var item = elements[i];
            if (!item.Visible) continue;
            if (item.List is { } list && ((RectangleF)item.VisibleBounds).Contains(p))
            {
                float steps = item.Horizontal && x != 0 ? x : -y;
                int distance = Math.Min(list.Pitch, list.Length);
                int delta = (int)Math.Clamp(Math.Round((double)steps * distance), int.MinValue, int.MaxValue);
                if (item.Enabled && delta != 0) Scroll(item.Name, delta);
                return;
            }
            if (item.Blocks || item.Row == null && item.Kind == "button" &&
                ((RectangleF)item.VisibleBounds).Contains(p)) return;
        }
    }
}
