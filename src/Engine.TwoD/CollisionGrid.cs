using System.Numerics;

namespace Engine.TwoD;

/// <summary>Sparse uniform grid. Very large bodies have a separate list. Indices are
/// assigned in tie-break order, independent of cell traversal or insertion order.</summary>
internal sealed class CollisionGrid
{
    private const int CellSize = 32;
    private readonly record struct Range(int Left, int Top, int Right, int Bottom)
    {
        public bool Large => ((long)Right - Left + 1) * ((long)Bottom - Top + 1) > 256;
        private static int Cell(double x) => (int)Math.Clamp(Math.Floor(x / CellSize), -1e9, 1e9);

        public static Range Of(CollisionShape shape, Vector2 delta = default)
        {
            var b = shape.Core;
            double r = shape.Radius;
            return new(Cell(Math.Min(b.X, shape.Left) - r + Math.Min(0, delta.X)),
                Cell(Math.Min(b.Y, shape.Top) - r + Math.Min(0, delta.Y)),
                Cell(Math.Max(b.Right, shape.Right) + r + Math.Max(0, delta.X)),
                Cell(Math.Max(b.Bottom, shape.Bottom) + r + Math.Max(0, delta.Y)));
        }
    }

    private readonly Dictionary<(int, int), List<int>> cells = [];
    private readonly Stack<List<int>> spare = [];
    private readonly List<int> large = [], result = [];
    private int[] stamps = [];
    private int stamp;

    public void Clear(int capacity)
    {
        foreach (var list in cells.Values)
        {
            list.Clear();
            spare.Push(list);
        }
        cells.Clear();
        large.Clear();
        if (capacity > stamps.Length) Array.Resize(ref stamps, Math.Max(capacity, stamps.Length * 2));
    }

    public void Add(int index, CollisionShape shape) => Insert(index, Range.Of(shape));

    private void Insert(int index, Range range)
    {
        if (range.Large) { large.Add(index); return; }
        for (int y = range.Top; y <= range.Bottom; y++)
        for (int x = range.Left; x <= range.Right; x++)
        {
            if (!cells.TryGetValue((x, y), out var list))
                cells.Add((x, y), list = spare.TryPop(out var old) ? old : []);
            list.Add(index);
        }
    }

    public void Move(int index, CollisionShape before, CollisionShape after)
    {
        var from = Range.Of(before);
        var to = Range.Of(after);
        if (from == to || from.Large && to.Large) return;
        if (from.Large) large.Remove(index);
        else
        {
            for (int y = from.Top; y <= from.Bottom; y++)
            for (int x = from.Left; x <= from.Right; x++)
            {
                var list = cells[(x, y)];
                list.Remove(index);
                if (list.Count == 0)
                {
                    cells.Remove((x, y));
                    spare.Push(list);
                }
            }
        }
        Insert(index, to);
    }

    // The caller finishes iterating before issuing another search.
    public List<int> Find(int count, CollisionShape shape, Vector2 delta = default)
    {
        var range = Range.Of(shape, delta);
        result.Clear();
        if (range.Large)
        {
            for (int i = 0; i < count; i++) result.Add(i);
            return result;
        }
        if (++stamp == 0) { Array.Clear(stamps); stamp = 1; }
        for (int y = range.Top; y <= range.Bottom; y++)
        for (int x = range.Left; x <= range.Right; x++)
        {
            if (!cells.TryGetValue((x, y), out var list)) continue;
            foreach (int index in list)
            {
                if (stamps[index] == stamp) continue;
                stamps[index] = stamp;
                result.Add(index);
            }
        }
        result.AddRange(large);
        result.Sort();
        return result;
    }
}
