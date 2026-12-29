using System.Numerics;

namespace Engine.TwoD;

public sealed partial class CollisionSpace2D
{
    // Each object belongs to one cell at one scale. Adding a large wall never
    // coarsens the grid for small bodies or forces them to be indexed again.
    private sealed class CollisionGrid
    {
        private sealed class Level(int exponent)
        {
            private readonly double size = Math.ScaleB(1d, exponent);
            public readonly Dictionary<(int, int), List<Entry>> Cells = [];

            public int Cell(double coordinate) => (int)Math.Clamp(Math.Floor(coordinate / size), -1e9, 1e9);
            // The other object's length is less than two cells. Allow
            // that length twice for a tile's origin and far edge, and
            // round outward for the stored edge and the cell key.
            public double Fringe(double edge) =>
                (Math.Abs(edge) + 4 * size + CollisionShape.FaceMargin) / (1 << 22) + CollisionShape.FaceMargin;

            public (int, int) Key(CollisionShape shape) =>
                (Cell((shape.Left + shape.Right) / 2), Cell((shape.Top + shape.Bottom) / 2));
        }

        private readonly Dictionary<int, Level> levels = [];
        private readonly Stack<List<Entry>> spare = [];
        private readonly List<Entry> result = [];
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

        private void Insert(Level level, (int, int) key, Entry entry)
        {
            if (!level.Cells.TryGetValue(key, out var list))
                level.Cells.Add(key, list = spare.TryPop(out var old) ? old : []);
            list.Add(entry);
            Insertions++;
        }

        private void Unlink(Level level, (int, int) key, Entry entry)
        {
            var list = level.Cells[key];
            list.Remove(entry);
            if (list.Count != 0) return;
            level.Cells.Remove(key);
            spare.Push(list);
        }

        // The caller finishes iterating before issuing another search.
        public List<Entry> Find(CollisionShape shape, Vector2 delta = default, Entry? after = null)
        {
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
                // A long ray or huge body can span billions of empty cells.
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 256)
                {
                    foreach (var list in level.Cells.Values) Collect(list);
                    continue;
                }
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    if (level.Cells.TryGetValue((x, y), out var list)) Collect(list);
            }
            result.Sort();
            return result;

            // For contacts, discard the first half of each pair before sorting.
            void Collect(List<Entry> list)
            {
                foreach (var item in list)
                    if (after == null || after.CompareTo(item) < 0) result.Add(item);
            }
        }
    }
}
