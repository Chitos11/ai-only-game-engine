using System.Drawing;

namespace Engine.Cli;

/// <summary>An immutable index. Build it when membership or order changes, not in the draw loop.</summary>
public sealed class UiKeys
{
    internal static readonly UiKeys Empty = new([]);
    private readonly string[] keys;
    private readonly Dictionary<string, int> index = new(StringComparer.Ordinal);
    public int Count => keys.Length;
    public string this[int position] => keys[position];

    public UiKeys(IEnumerable<string> keys)
    {
        this.keys = keys.ToArray();
        for (int i = 0; i < Count; i++)
        {
            string key = this.keys[i];
            if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException($"Empty list key at [{i}].");
            if (!index.TryAdd(key, i))
                throw new ArgumentException($"Duplicate list key '{key}' at [{index[key]}] and [{i}].");
        }
    }

    internal int Find(string key) => index.GetValueOrDefault(key, -1);

    // Prefer the following neighbour on a tie. Only a changed index can require a search.
    internal int Nearest(UiKeys old, int position)
    {
        for (int d = 0; position + d < old.Count || position - d >= 0; d++)
        {
            if (position + d < old.Count && index.TryGetValue(old[position + d], out int next)) return next;
            if (d != 0 && position >= d && index.TryGetValue(old[position - d], out int prev)) return prev;
        }
        return Math.Min(position, Count - 1);
    }
}

/// <summary>One copy of the item template. Field names passed to Set are local to this row.</summary>
public sealed class UiRow
{
    private readonly Dictionary<string, UiElement> fields = new(StringComparer.Ordinal);
    public string Key { get; }
    public int Index { get; internal set; }
    internal UiList List { get; }
    internal UiKeys Order { get; private set; } = UiKeys.Empty;
    internal UiElement Root { get; }
    internal Rectangle Clip;
    internal int End;

    internal UiRow(UiList list, string key)
    {
        List = list;
        Key = key;
        Root = Copy(list.Root);
    }

    private UiElement Copy(UiElement source)
    {
        var item = new UiElement(UiLayout.ItemName(List.Owner.Name, Key, source.Name), source.Kind)
        {
            Row = this, Field = source.Name, Submit = source.Submit, Width = source.Width, Height = source.Height,
            X = source.X, Y = source.Y, Anchor = source.Anchor, Align = source.Align,
            Horizontal = source.Horizontal, Gap = source.Gap, Padding = source.Padding, Blocks = source.Blocks,
            Font = source.Font, FontSize = source.FontSize, Bold = source.Bold, Wrap = source.Wrap, Styled = source.Styled,
            DeclaredKey = source.DeclaredKey, Translations = source.Translations, Next = source.Next
        };
        fields.Add(source.Name, item);
        foreach (var child in source.Children) item.Children.Add(Copy(child));
        return item;
    }

    internal UiElement? Find(string field) => fields.GetValueOrDefault(field);

    public void Set(string field, string? text = null, bool visible = true, bool enabled = true, bool windowOnly = false)
    {
        var item = Find(field) ?? throw new ArgumentException($"Unknown field '{field}' in list '{List.Owner.Name}'.");
        item.Bind(text, visible, enabled, windowOnly);
    }

    public void SetMessage(string field, string key, params ReadOnlySpan<TextValue> values) =>
        (Find(field) ?? throw new ArgumentException($"Unknown field '{field}' in list '{List.Owner.Name}'."))
            .SetMessage(key, values);

    internal void Bind(int index)
    {
        Index = index;
        Order = List.Keys;
        foreach (var item in fields.Values) item.Bind(null, true, true, false);
        List.Bind?.Invoke(this);
    }

    internal void Retire()
    {
        foreach (var item in fields.Values)
        {
            item.CanFocus = false;
            item.Reason = "scrolledOut";
            item.Visible = false;
        }
    }
}

internal sealed class UiList(UiElement owner, int extent, UiElement root, Dictionary<string, UiElement> template)
{
    public UiElement Owner => owner;
    public UiElement Root => root;
    public Dictionary<string, UiElement> Template { get; } = template;
    public UiKeys Keys { get; private set; } = UiKeys.Empty;
    public UiKeys Source = UiKeys.Empty;
    public Action<UiRow>? Bind;
    public Rectangle Viewport { get; private set; }
    public long Offset { get; private set; }
    public int End;
    public bool HasFocusTarget;
    public int First { get; private set; }
    public int Stop { get; private set; }
    public Rectangle SampleSlot => Owner.Horizontal ? new(0, 0, extent, Viewport.Height) : new(0, 0, Viewport.Width, extent);
    public int Pitch => extent + Owner.Gap;
    public int Length => Owner.Horizontal ? Viewport.Width : Viewport.Height;
    private long Content => (long)Keys.Count * Pitch - Owner.Gap;
    private long Maximum => Math.Max(0, Content - Length);
    private Dictionary<string, UiRow> rows = new(StringComparer.Ordinal), spare = new(StringComparer.Ordinal);

    private readonly bool hasButtons = template.Values.Any(field => field.Kind == "button");
    private readonly Dictionary<int, UiRow> probes = [];

    // Bindings determine visibility before layout. A disabled button still takes focus.
    private static bool HasShownButton(UiElement node)
    {
        if (!node.Show) return false;
        if (node.Kind == "button") return true;
        foreach (var child in node.Children)
            if (HasShownButton(child)) return true;
        return false;
    }

    public int FindButtonRow(int start, int step)
    {
        if (!hasButtons) return -1;
        // Only the last page can be needed by Materialize. Allow one extra partial slot.
        int page = Stop - First + 1;
        for (int i = start; i >= 0 && i < Keys.Count; i += step)
        {
            if (!rows.TryGetValue(Keys[i], out var row))
            {
                probes.Remove(i - step * page);
                row = new UiRow(this, Keys[i]);
                row.Bind(i);
                probes.Add(i, row);
            }
            if (HasShownButton(row.Root)) return i;
        }
        return -1;
    }

    public void EndSearch() => probes.Clear();

    public void Begin(Rectangle viewport)
    {
        if (Source != Keys)
        {
            if (Source.Count == 0 || Keys.Count == 0) Offset = 0;
            else
            {
                int anchor = Math.Min(First, Keys.Count - 1);
                Offset += (long)(Source.Nearest(Keys, anchor) - anchor) * Pitch;
            }
            Keys = Source;
        }
        HasFocusTarget = false;
        Viewport = viewport;
        Offset = Math.Clamp(Offset, 0, Maximum);
        First = (int)((Offset + Owner.Gap) / Pitch);
        Stop = viewport.Width <= 0 || viewport.Height <= 0 ? First :
            (int)Math.Min(Keys.Count, (Offset + Length + Pitch - 1) / Pitch);
    }

    public UiRow Materialize(int index, out Rectangle slot, bool reuse)
    {
        string key = Keys[index];
        if (!probes.Remove(index, out var row))
        {
            bool found = rows.Remove(key, out row);
            row ??= new UiRow(this, key);
            if (!found || !reuse) row.Bind(index);
        }
        spare.Add(key, row);
        int start = (int)((long)index * Pitch - Offset);
        slot = Viewport;
        if (Owner.Horizontal)
        {
            slot.X += start;
            slot.Width = Math.Min(extent, int.MaxValue - Math.Max(0, slot.X));
        }
        else
        {
            slot.Y += start;
            slot.Height = Math.Min(extent, int.MaxValue - Math.Max(0, slot.Y));
        }
        row.Clip = Rectangle.Intersect(Viewport, slot);
        return row;
    }

    public void Finish()
    {
        foreach (var row in rows.Values) row.Retire();
        rows.Clear();
        (rows, spare) = (spare, rows);
    }

    public bool Move(long position)
    {
        long value = Math.Clamp(position, 0, Maximum);
        if (value == Offset) return false;
        Offset = value;
        return true;
    }

    public bool Show(int index, bool align)
    {
        long start = (long)index * Pitch;
        if (align || start < Offset || extent > Length) return Move(start);
        return start + extent > Offset + Length && Move(start + extent - Length);
    }

    // A tall (or wide) slot may put a named button beyond the first page of the row.
    public bool ShowField(UiElement field)
    {
        if (extent <= Length || !field.Visible || Length <= 0 || field.Row == null) return false;
        int distance = Owner.Horizontal ? field.Bounds.Left - Viewport.Left : field.Bounds.Top - Viewport.Top;
        int size = Owner.Horizontal ? field.Bounds.Width : field.Bounds.Height;
        long start = (long)field.Row.Index * Pitch;
        long delta = distance < 0 || size > Length ? distance : Math.Max(0L, (long)distance + size - Length);
        return Move(Math.Clamp(Offset + delta, start, start + extent - Length));
    }

    public Rectangle Thumb()
    {
        if (Maximum == 0 || Length <= 0) return Rectangle.Empty;
        int length = Math.Min(Length, Math.Max(2, (int)((long)Length * Length / Content)));
        int start = (int)((Int128)(Length - length) * Offset / Maximum);
        int width = Math.Min(3, Viewport.Width), height = Math.Min(3, Viewport.Height);
        return Owner.Horizontal
            ? new(Viewport.Left + start, Viewport.Bottom - height, length, height)
            : new(Viewport.Right - width, Viewport.Top + start, width, length);
    }
}
