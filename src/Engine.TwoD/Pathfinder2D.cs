using System.Numerics;

namespace Engine.TwoD;

/// <summary>A bounded reusable A* workspace. Share between sequential searches, never save it in a world.</summary>
public sealed class Pathfinder2D
{
    private struct Node
    {
        public int Search, Cost, Parent;
        public bool Closed;
    }

    private readonly Node[] nodes;
    private readonly PriorityQueue<int, (int Total, int Estimate, int Cell)> open = new();
    private int search;
    public int Columns { get; }
    public int Rows { get; }
    public float CellSize { get; }
    public Vector2 Origin { get; }
    public bool Diagonals { get; }

    public Pathfinder2D(TileMap2D map, bool diagonals = true)
        : this(map.Columns, map.Rows, map.TileSize, default, diagonals) { }

    public Pathfinder2D(int columns, int rows, float cellSize, Vector2 origin = default, bool diagonals = true)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rows);
        if ((long)columns * rows > 4_194_304)
            throw new ArgumentOutOfRangeException(nameof(columns), "Use at most 4,194,304 cells per search grid.");
        if (!float.IsFinite(cellSize) || cellSize <= 0) throw new ArgumentOutOfRangeException(nameof(cellSize));
        RequireFinite(origin, nameof(origin));
        (Columns, Rows, CellSize, Origin, Diagonals) = (columns, rows, cellSize, origin, diagonals);
        // Float centers must round back to their own cells even at the far edge.
        if (!Representable(origin.X, columns) || !Representable(origin.Y, rows))
            throw new ArgumentOutOfRangeException(nameof(cellSize), "Use a larger cell or move the origin closer to zero.");
        nodes = new Node[columns * rows];

        bool Representable(float start, int count)
        {
            double extent = (double)count * cellSize;
            float edge = (float)(start + extent);
            float largest = Math.Max(Math.Abs(start), Math.Abs(edge));
            return extent <= float.MaxValue && float.IsFinite(edge) && MathF.BitIncrement(largest) - largest < cellSize;
        }
    }

    // A free center may still be unreachable. Keep searching until we reach
    // its distance or exhaust the frontier. Distance one needs no extra probes.
    private long CloserFreeCell(CollisionSpace2D.PathProbe probe, int goal, long squared)
    {
        if (squared == 1) return 0;
        int radius = (int)Math.Sqrt(squared - 1);
        int x = goal % Columns, y = goal / Columns;
        for (int j = Math.Max(0, y - radius); j <= Math.Min(Rows - 1, y + radius); j++)
        for (int i = Math.Max(0, x - radius); i <= Math.Min(Columns - 1, x + radius); i++)
        {
            long dx = x - i, dy = y - j;
            long distance = dx * dx + dy * dy;
            if (distance == 0 || distance >= squared) continue;
            var center = Center(j * Columns + i);
            if (probe.Blocker(center, center) == null) return distance;
        }
        return 0;
    }

    private static void RequireFinite(Vector2 point, string name)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y))
            throw new ArgumentOutOfRangeException(name, "Use finite world coordinates.");
    }

    private (double X, double Y) Cell(Vector2 point) =>
        (Math.Floor(((double)point.X - Origin.X) / CellSize), Math.Floor(((double)point.Y - Origin.Y) / CellSize));

    private int Index((double X, double Y) cell) =>
        cell.X >= 0 && cell.X < Columns && cell.Y >= 0 && cell.Y < Rows ? (int)cell.Y * Columns + (int)cell.X : -1;

    private Vector2 Center(int id) =>
        new((float)(Origin.X + (id % Columns + .5) * CellSize), (float)(Origin.Y + (id / Columns + .5) * CellSize));

    public bool SameCell(Vector2 first, Vector2 second)
    {
        RequireFinite(first, nameof(first));
        RequireFinite(second, nameof(second));
        return Cell(first) == Cell(second);
    }

    /// <summary>Replace this actor's walk. Failure leaves a stopped walk, optionally usable via TakeClosest.</summary>
    public PathResult2D Find(CollisionSpace2D space, string id, Vector2 goal, ref PathWalk2D walk,
        int maxVisited = int.MaxValue, ReadOnlySpan<string> ignore = default)
    {
        RequireFinite(goal, nameof(goal));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxVisited);
        var probe = new CollisionSpace2D.PathProbe(space, id, ignore);
        var route = PathWalk2D.Edit(ref walk);
        route.Start = probe.Body.Center;
        route.Turn = -1;
        route.Obstruction = null;
        route.Goal = goal;
        route.Points.Clear();
        route.Next = 0;
        var here = route.Start;
        int start = Index(Cell(here)), closest = -1, visited = 0;
        var target = Cell(goal);
        int finish = Index(target);
        if (start < 0) return Complete(PathFailure2D.Outside, null);

        Vector2 anchor = Center(start);
        if (probe.Blocker(here, here) is { } overlap) return Complete(PathFailure2D.StartBlocked, overlap);
        if (here != anchor)
        {
            // Give each leg its own waypoint: slow and fast movers take the same bend.
            Vector2 bend = new(anchor.X, here.Y);
            if ((probe.Blocker(here, bend) ?? probe.Blocker(bend, anchor)) is { } first)
            {
                bend = new(here.X, anchor.Y);
                if (probe.Blocker(here, bend) != null || probe.Blocker(bend, anchor) != null)
                    return Complete(PathFailure2D.StartBlocked, first);
            }
            if (bend != here && bend != anchor) route.Points.Add(bend);
            route.Points.Add(anchor);
        }

        var goalBlocker = finish < 0 ? null : probe.Blocker(Center(finish), Center(finish));
        open.Clear();
        if (search == int.MaxValue)
        {
            Array.Clear(nodes);
            search = 0;
        }
        search++;
        Enqueue(start, -1, 0);
        CollisionTarget2D? frontier = null;
        bool truncated = false;
        double nearest = double.PositiveInfinity;
        int tieBound = int.MaxValue;
        long squared = long.MaxValue, possible = long.MaxValue;
        while (open.TryDequeue(out int current, out var priority))
        {
            ref Node node = ref nodes[current];
            if (node.Closed) continue; // A cheaper entry for the same cell was popped first.
            // Once even a cost tie is impossible, prove that no closer center
            // is free. Don't scan a large area around a still-distant goal.
            if (priority.Total > tieBound && squared <= visited && squared <= possible)
            {
                possible = CloserFreeCell(probe, finish, squared);
                if (possible == 0) break;
            }
            if (visited == maxVisited) { truncated = true; break; }
            node.Closed = true;
            visited++;
            int x = current % Columns, y = current / Columns;
            // Squared cell distance minus the constant target term, even for out-of-bounds goals.
            double distance = x * (x - 2 * target.X) + y * (y - 2 * target.Y);
            if (distance < nearest || distance == nearest && (goalBlocker == null
                    ? current < closest
                    : (node.Cost, current).CompareTo((nodes[closest].Cost, closest)) < 0))
            {
                nearest = distance;
                closest = current;
                if (goalBlocker != null)
                {
                    long dx = x - finish % Columns, dy = y - finish / Columns;
                    squared = dx * dx + dy * dy;
                    // h = 10*max + (4 or 10)*min. By Cauchy-Schwarz this
                    // bounds g+h for every equally close cell with g <= ours.
                    tieBound = node.Cost + (int)Math.Sqrt((Diagonals ? 116 : 200) * squared);
                }
            }
            if (current == finish) return Complete(PathFailure2D.None, null);

            Vector2 from = Center(current);
            int x0 = Math.Max(x - 1, 0), x1 = Math.Min(x + 1, Columns - 1);
            int y0 = Math.Max(y - 1, 0), y1 = Math.Min(y + 1, Rows - 1);
            var edges = probe.Around(Center(y0 * Columns + x0), Center(y1 * Columns + x1));
            double blockedDistance = double.PositiveInfinity;
            for (int ny = y0; ny <= y1; ny++)
            for (int nx = x0; nx <= x1; nx++)
            {
                bool diagonal = nx != x && ny != y;
                if (diagonal && !Diagonals) continue;
                int next = ny * Columns + nx, cost = node.Cost + (diagonal ? 14 : 10);
                ref Node neighbor = ref nodes[next];
                if (neighbor.Search == search && (neighbor.Closed || neighbor.Cost <= cost)) continue;
                if (edges.Blocker(from, Center(next)) is { } obstacle)
                {
                    double beyond = nx * (nx - 2 * target.X) + ny * (ny - 2 * target.Y);
                    if (frontier == null || closest == current && beyond < blockedDistance)
                    {
                        frontier = obstacle;
                        blockedDistance = beyond;
                    }
                    continue;
                }
                Enqueue(next, current, cost);
            }
        }

        if (finish < 0) return Complete(PathFailure2D.Outside, null, truncated);
        if (goalBlocker != null) return Complete(PathFailure2D.GoalBlocked, goalBlocker, truncated);
        return truncated ? Complete(PathFailure2D.Limit, null, true) : Complete(PathFailure2D.Unreachable, frontier);

        void Enqueue(int cell, int parent, int cost)
        {
            nodes[cell] = new Node { Search = search, Cost = cost, Parent = parent };
            int estimate = 0;
            if (finish >= 0)
            {
                int dx = Math.Abs(cell % Columns - finish % Columns);
                int dy = Math.Abs(cell / Columns - finish / Columns);
                estimate = 10 * (dx + dy) - (Diagonals ? 6 * Math.Min(dx, dy) : 0);
            }
            open.Enqueue(cell, (cost + estimate, estimate, cell));
        }

        PathResult2D Complete(PathFailure2D reason, CollisionTarget2D? blocker, bool limited = false)
        {
            int prefix = route.Points.Count;
            for (int i = closest; i >= 0 && i != start; i = nodes[i].Parent) route.Points.Add(Center(i));
            route.Points.Reverse(prefix, route.Points.Count - prefix);
            route.Reason = reason;
            route.Blocker = blocker;
            route.Status = reason != PathFailure2D.None ? WalkStatus2D.Blocked :
                route.Points.Count == 0 ? WalkStatus2D.Arrived : WalkStatus2D.Walking;
            return new(reason, closest < 0 ? 0 : nodes[closest].Cost, visited,
                closest < 0 ? null : Center(closest), blocker, limited);
        }
    }
}
