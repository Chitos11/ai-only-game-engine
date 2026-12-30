using System.Numerics;

namespace Engine.TwoD;

public sealed partial class CollisionSpace2D
{
    // Each object belongs to one cell at one scale. Adding a large wall never
    // coarsens the grid for small bodies or forces them to be indexed again.
    private sealed class CollisionGrid
    {
        // A value key keeps the small, frequent neighbor lookups inexpensive.
        private readonly record struct CellKey(int X, int Y);

        private sealed class Level(int exponent)
        {
            public readonly double Size = Math.ScaleB(1d, exponent);
            private readonly double inverseSize = Math.ScaleB(1d, -exponent);
            // Dictionary enumeration walks deleted slots too. Keep the scan
            // range dense even after a crowd disperses, and reuse capacity
            // when it returns. Result order comes from the final sort.
            public readonly Dictionary<CellKey, int> Index = [];
            public readonly List<(CellKey Key, List<Entry> Items)> Cells = [];

            public int Cell(double coordinate) => (int)Math.Clamp(Math.Floor(coordinate * inverseSize), -1e9, 1e9);
            // The other object's length is less than two cells. Allow
            // that length twice for a tile's origin and far edge, and
            // round outward for the stored edge and the cell key.
            public double Fringe(double edge) =>
                (Math.Abs(edge) + 4 * Size + CollisionShape.FaceMargin) / (1 << 22) + CollisionShape.FaceMargin;

            public CellKey Key(CollisionShape shape) =>
                new(Cell((shape.Left + shape.Right) / 2), Cell((shape.Top + shape.Bottom) / 2));
        }

        private readonly Dictionary<int, Level> levels = [];
        private readonly Stack<List<Entry>> spare = [];
        private readonly ThreadLocal<List<Entry>> results = new(static () => []);
        public List<Entry> Entries { get; } = [];
        public long Insertions { get; private set; }

        // The longest extent is in [cell size, 2 * cell size). A body's
        // center can therefore be at most one cell beyond a search region.
        private static int Exponent(CollisionShape shape) =>
            Math.ILogB(Math.Max(shape.Core.Width, shape.Core.Height) + 2d * shape.Radius);

        public void Add(Entry entry)
        {
            var shape = entry.Shape;
            int exponent = Exponent(shape);
            if (!levels.TryGetValue(exponent, out var level)) levels.Add(exponent, level = new(exponent));
            Insert(level, level.Key(shape), entry);
            if (Entries.Count == 0 || Entries[^1].CompareTo(entry) < 0) Entries.Add(entry);
            else Entries.Insert(~Entries.BinarySearch(entry), entry);
        }

        public void Remove(Entry entry)
        {
            var shape = entry.Shape;
            int exponent = Exponent(shape);
            var level = levels[exponent];
            Unlink(level, level.Key(shape), entry);
            if (level.Cells.Count == 0) levels.Remove(exponent);
            Entries.RemoveAt(Entries.BinarySearch(entry));
        }

        public void Move(Entry entry, CollisionShape before)
        {
            var level = levels[Exponent(before)];
            var from = level.Key(before);
            var to = level.Key(entry.Shape);
            if (from == to) return;
            Unlink(level, from, entry);
            Insert(level, to, entry);
        }

        private void Insert(Level level, CellKey key, Entry entry)
        {
            if (!level.Index.TryGetValue(key, out int slot))
            {
                slot = level.Cells.Count;
                level.Index.Add(key, slot);
                level.Cells.Add((key, spare.TryPop(out var old) ? old : []));
            }
            level.Cells[slot].Items.Add(entry);
            Insertions++;
        }

        private void Unlink(Level level, CellKey key, Entry entry)
        {
            int slot = level.Index[key];
            var list = level.Cells[slot].Items;
            list.Remove(entry);
            if (list.Count != 0) return;
            level.Index.Remove(key);
            int last = level.Cells.Count - 1;
            if (slot != last)
            {
                var moved = level.Cells[last];
                level.Cells[slot] = moved;
                level.Index[moved.Key] = slot;
            }
            level.Cells.RemoveAt(last);
            spare.Push(list);
        }

        // A path edge can follow any staircase inside the rectangle. Only
        // a cast or a movement sweep may discard cells outside the segment.
        public List<Entry> FindArea(CollisionShape shape, Vector2 delta = default, Entry? after = null,
            string? layer = null) => Find(shape, delta, false, layer, after);

        public List<Entry> FindSegment(CollisionShape shape, Vector2 delta, string? layer = null) =>
            Find(shape, delta, delta.X != 0 && delta.Y != 0, layer, null);

        // Borrowed until this thread's next search in this space.
        private List<Entry> Find(CollisionShape shape, Vector2 delta, bool diagonal, string? layer, Entry? after)
        {
            var result = results.Value!;
            result.Clear();
            double rx = shape.Radius + shape.Error(true) + CollisionShape.FaceMargin;
            double ry = shape.Radius + shape.Error(false) + CollisionShape.FaceMargin;
            double left = shape.Left - rx + Math.Min(0, delta.X);
            double top = shape.Top - ry + Math.Min(0, delta.Y);
            double right = shape.Right + rx + Math.Max(0, delta.X);
            double bottom = shape.Bottom + ry + Math.Max(0, delta.Y);
            foreach (var level in levels.Values)
            {
                int x0 = level.Cell(left - level.Fringe(left)) - 1, x1 = level.Cell(right + level.Fringe(right)) + 1;
                int y0 = level.Cell(top - level.Fringe(top)) - 1, y1 = level.Cell(bottom + level.Fringe(bottom)) + 1;
                long width = x1 - x0 + 1, height = y1 - y0 + 1;
                if (!diagonal && width * height <= level.Cells.Count)
                {
                    for (int y = y0; y <= y1; y++) Scan(y, x0, x1);
                    continue;
                }
                // A clamped row represents an unbounded interval. Fall back to
                // the bounding box there, and for short or axis-aligned casts.
                bool trim = diagonal && width > 5 && height > 5 && y0 > -1e9 && y1 < 1e9;
                double fx = 0, fy = 0, cost = width * height;
                if (trim)
                {
                    fx = level.Fringe(Math.Max(Math.Abs(left), Math.Abs(right)));
                    fy = level.Fringe(Math.Max(Math.Abs(top), Math.Abs(bottom)));
                    cost = height * (4 + (shape.Core.Width + 2 * (rx + fx)) / level.Size)
                         + width * (3 + (shape.Core.Height + 2 * (ry + fy)) / level.Size);
                }

                // Never walk billions of empty cells, even for huge rays.
                if (cost > level.Cells.Count)
                {
                    foreach (var ((x, y), list) in level.Cells)
                    {
                        if (x < x0 || x > x1 || y < y0 || y > y1) continue;
                        if (trim)
                        {
                            var (lo, hi) = Columns(y);
                            if (x < lo || x > hi) continue;
                        }
                        Collect(list);
                    }
                    continue;
                }
                for (int y = y0; y <= y1; y++)
                {
                    var (lo, hi) = trim ? Columns(y) : (x0, x1);
                    Scan(y, lo, hi);
                }

                void Scan(int y, int lo, int hi)
                {
                    for (int x = lo; x <= hi; x++)
                        if (level.Index.TryGetValue(new(x, y), out int slot)) Collect(level.Cells[slot].Items);
                }

                (int, int) Columns(int row)
                {
                    // Objects indexed in this row extend up to one cell on
                    // either side. Project that slab onto X, expanding by
                    // the moving shape and both axes' rounding margins.
                    double a = ((row - 1) * level.Size - (shape.Bottom + ry + fy)) / delta.Y;
                    double b = ((row + 2) * level.Size - (shape.Top - ry - fy)) / delta.Y;
                    double dx0 = Math.Clamp(a, 0, 1) * delta.X, dx1 = Math.Clamp(b, 0, 1) * delta.X;
                    int lo = level.Cell(shape.Left - rx - fx + Math.Min(dx0, dx1)) - 1;
                    int hi = level.Cell(shape.Right + rx + fx + Math.Max(dx0, dx1)) + 1;
                    return (Math.Max(lo, x0), Math.Min(hi, x1));
                }
            }
            result.Sort();
            return result;

            void Collect(List<Entry> list)
            {
                foreach (var item in list)
                    if ((layer == null || item.Layer == layer) && (after == null || after.CompareTo(item) < 0))
                        result.Add(item);
            }
        }
    }
}
