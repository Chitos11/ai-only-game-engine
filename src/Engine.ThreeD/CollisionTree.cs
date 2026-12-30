using System.Numerics;

namespace Engine.ThreeD;

public sealed partial class CollisionSpace3D
{
    // Dynamic bounding volume tree. A leaf represents one registered body at
    // any scale. The shape tests never depend on tree topology or traversal order.
    private sealed class CollisionTree
    {
        private sealed class Node(Entry? item)
        {
            public readonly Entry? Item = item;
            public Node? Parent;
            public Node A = null!, B = null!;
            public Vector3 Min, Max;
            public int Height;

            public void Set(Node a, Node b)
            {
                A = a;
                B = b;
                a.Parent = b.Parent = this;
                Min = Vector3.Min(a.Min, b.Min);
                Max = Vector3.Max(a.Max, b.Max);
                Height = 1 + Math.Max(a.Height, b.Height);
            }

            // Use conservative bounds for both shared faces and rounded stops.
            public void Fit(CollisionShape shape)
            {
                Min = Lower(shape.Center, shape.Extent);
                Max = Upper(shape.Center, shape.Extent);
            }

            public double Growth(Node leaf)
            {
                var low = Vector3.Min(Min, leaf.Min);
                var high = Vector3.Max(Max, leaf.Max);
                return Area(low, high) - Area(Min, Max);

                static double Area(Vector3 min, Vector3 max)
                {
                    double x = (double)max.X - min.X, y = (double)max.Y - min.Y, z = (double)max.Z - min.Z;
                    return x * y + y * z + z * x;
                }
            }
        }

        // Apply the same outward rounding to indexed leaves and to the
        // query body. Either can be the mover in a spawn-ordered pair.
        private static Vector3 Lower(Vector3 center, Vector3 extent)
        {
            for (int i = 0; i < 3; i++)
                center[i] = MathF.BitDecrement((float)((double)center[i] - extent[i] -
                    CollisionShape.FaceBound(center[i], extent[i])));
            return center;
        }

        private static Vector3 Upper(Vector3 center, Vector3 extent)
        {
            for (int i = 0; i < 3; i++)
                center[i] = MathF.BitIncrement((float)((double)center[i] + extent[i] +
                    CollisionShape.FaceBound(center[i], extent[i])));
            return center;
        }

        private Node? root;
        private readonly Dictionary<Entry, Node> leaves = [];
        private readonly ThreadLocal<List<Entry>> results = new(static () => []);
        public List<Entry> Entries { get; } = [];
        public long Insertions { get; private set; }
        private long tests;
        public long Tests => Volatile.Read(ref tests);

        public void Add(Entry entry)
        {
            var leaf = new Node(entry);
            leaf.Fit(entry.Shape);
            leaves.Add(entry, leaf);
            if (Entries.Count == 0 || Entries[^1].CompareTo(entry) < 0) Entries.Add(entry);
            else Entries.Insert(~Entries.BinarySearch(entry), entry);
            Insert(leaf, null);
        }

        public void Remove(Entry entry)
        {
            Detach(leaves[entry]);
            leaves.Remove(entry);
            Entries.RemoveAt(Entries.BinarySearch(entry));
        }

        public void Move(Entry entry)
        {
            var leaf = leaves[entry];
            var min = leaf.Min;
            var max = leaf.Max;
            leaf.Fit(entry.Shape);
            if (leaf.Min == min && leaf.Max == max) return;
            // Reuse the removed branch even on teleports to new regions.
            var branch = Detach(leaf);
            Insert(leaf, branch);
        }

        private void Insert(Node leaf, Node? branch)
        {
            Insertions++;
            if (root == null) { root = leaf; return; }
            var sibling = root;
            while (sibling.Item == null)
            {
                var a = sibling.A;
                var b = sibling.B;
                double left = a.Growth(leaf), right = b.Growth(leaf);
                sibling = left < right || left == right && a.Height < b.Height ? a : b;
            }
            branch ??= new(null);
            Replace(sibling, branch);
            branch.Set(sibling, leaf);
            Refit(branch.Parent);
        }

        private Node? Detach(Node leaf)
        {
            var branch = leaf.Parent;
            if (branch == null) root = null;
            else
            {
                Replace(branch, branch.A == leaf ? branch.B : branch.A);
                Refit(branch.Parent);
                leaf.Parent = null;
            }
            return branch;
        }

        private void Replace(Node before, Node after)
        {
            after.Parent = before.Parent;
            if (after.Parent is not { } parent) root = after;
            else if (parent.A == before) parent.A = after;
            else parent.B = after;
        }

        private void Refit(Node? node)
        {
            while (node != null)
            {
                var a = node.A;
                var b = node.B;
                if (a.Height < b.Height) (a, b) = (b, a);
                if (a.Height - b.Height > 1)
                {
                    // Promote the taller child, transferring its shorter branch.
                    var high = a.A;
                    var low = a.B;
                    if (high.Height < low.Height) (high, low) = (low, high);
                    Replace(node, a);
                    node.Set(low, b);
                    a.Set(high, node);
                    node = a.Parent;
                }
                else
                {
                    node.Set(a, b);
                    node = node.Parent;
                }
            }
        }

        public List<Entry> Find(CollisionShape shape, Vector3 delta = default, Entry? after = null)
        {
            var result = results.Value!;
            result.Clear();
            int visited = 0;
            Vector3 origin = shape.Center, end = origin + delta, extent = shape.Extent;
            var min = Lower(Vector3.Min(origin, end), extent);
            var max = Upper(Vector3.Max(origin, end), extent);
            bool diagonal = delta.X != 0 && delta.Y != 0 || delta.Z != 0 && (delta.X != 0 || delta.Y != 0);
            if (root != null) Search(root);
            Interlocked.Add(ref tests, visited);
            result.Sort();
            return result;

            void Search(Node node)
            {
                visited++;
                if (min.X > node.Max.X || max.X < node.Min.X ||
                    min.Y > node.Max.Y || max.Y < node.Min.Y ||
                    min.Z > node.Max.Z || max.Z < node.Min.Z) return;
                // A diagonal segment occupies only a sliver of its bounding box.
                if (diagonal && !AlongSegment(node)) return;
                if (node.Item is { } entry)
                {
                    if (after == null || after.CompareTo(entry) < 0) result.Add(entry);
                    return;
                }
                Search(node.A);
                Search(node.B);
            }

            bool AlongSegment(Node node)
            {
                double start = 0, stop = 1;
                for (int axis = 0; axis < 3; axis++)
                {
                    double d = delta[axis];
                    if (d == 0) continue;
                    double lo = (double)node.Min[axis] - extent[axis] - origin[axis];
                    double hi = (double)node.Max[axis] + extent[axis] - origin[axis];
                    start = Math.Max(start, (d > 0 ? lo : hi) / d);
                    stop = Math.Min(stop, (d > 0 ? hi : lo) / d);
                    if (start > stop) return false;
                }
                return true;
            }
        }
    }
}
