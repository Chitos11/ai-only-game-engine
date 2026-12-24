namespace Engine.Windows;

/// <summary>Fixed-height rows with scroll-to-focus and pointer hit testing in canvas coordinates.</summary>
public sealed class MenuList
{
    public int Count { get; }
    public int Rows { get; }
    public int Selected { get; private set; }
    public int First { get; private set; }

    public MenuList(int count, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        Count = count;
        Rows = rows;
    }

    public void Move(int delta)
    {
        Selected = (int)Math.Clamp((long)Selected + delta, 0, Count - 1);
        First = Math.Clamp(First, Selected - Rows + 1, Selected);
    }

    public int HitTest(RectangleF area, PointF pointer)
    {
        if (!area.Contains(pointer)) return -1;
        int index = First + (int)((pointer.Y - area.Top) / area.Height * Rows);
        return index < Count ? index : -1;
    }
}
