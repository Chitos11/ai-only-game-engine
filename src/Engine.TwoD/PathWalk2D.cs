using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Engine.TwoD;

public enum WalkStatus2D { Idle, Walking, Arrived, Blocked }
public enum PathFailure2D { None, StartBlocked, GoalBlocked, Outside, Unreachable, Limit, Obstructed }

/// <summary>Cost and Closest describe the returned route, including a partial route on failure.</summary>
public readonly record struct PathResult2D(PathFailure2D Reason, int Cost, int Visited, Vector2? Closest,
    CollisionTarget2D? Blocker, bool Truncated)
{
    public bool Found => Reason == PathFailure2D.None;
}

/// <summary>Give each actor a default field. Mutating a walk invalidates older copies.</summary>
public readonly struct PathWalk2D : IJsonOnSerializing
{
    internal sealed class Route
    {
        public Vector2 Start { get; set; }
        public Vector2 Goal { get; set; }
        public WalkStatus2D Status { get; set; }
        public PathFailure2D Reason { get; set; }
        public CollisionTarget2D? Blocker { get; set; }
        public CollisionTarget2D? Obstruction { get; set; }
        public List<Vector2> Points { get; set; } = [];
        public int Next { get; set; }

        [JsonIgnore] internal long Revision;
        [JsonIgnore] internal int Turn = -1;

        // Skip crossed centers only along the current run. The turn itself must
        // be reached on both axes, even when a capped step rounded just short.
        internal void Advance(Vector2 here)
        {
            while (Next < Points.Count)
            {
                if (Turn < Next)
                {
                    Turn = Next;
                    var direction = Direction(Points[Next], Next == 0 ? Start : Points[Next - 1]);
                    while (Turn + 1 < Points.Count && Direction(Points[Turn + 1], Points[Turn]) == direction)
                        Turn++;
                }
                var next = Points[Next];
                if (next != here && (Next == Turn || !Passed(here.X, next.X, Points[Turn].X)
                                                   || !Passed(here.Y, next.Y, Points[Turn].Y))) break;
                Next++;
            }

            static (int, int) Direction(Vector2 end, Vector2 start) =>
                (end.X.CompareTo(start.X), end.Y.CompareTo(start.Y));

            static bool Passed(float value, float waypoint, float turn) =>
                turn > waypoint ? value >= waypoint : turn < waypoint ? value <= waypoint : value == waypoint;
        }
    }

    [JsonInclude] internal Route? Saved { get; }
    [JsonIgnore] private readonly long revision;

    [JsonConstructor]
    internal PathWalk2D(Route? saved) => (Saved, revision) = (saved, saved?.Revision ?? 0);

    // A struct copy must never silently observe another field's writes to the
    // reusable buffer. Check before use and during snapshot serialization.
    internal Route? Checked()
    {
        if (Saved != null && Saved.Revision != revision)
            throw new InvalidOperationException("Stale PathWalk2D copy. Start each field at default and call Find separately.");
        return Saved;
    }

    void IJsonOnSerializing.OnSerializing() => Checked();

    internal static Route Edit(ref PathWalk2D walk)
    {
        var route = walk.Checked() ?? new Route();
        route.Revision++;
        walk = new(route);
        return route;
    }

    [JsonIgnore] public Vector2 Goal => Checked()?.Goal ?? default;
    [JsonIgnore] public WalkStatus2D Status => Checked()?.Status ?? WalkStatus2D.Idle;
    [JsonIgnore] public PathFailure2D Reason => Checked() is { } route
        ? route.Obstruction != null ? PathFailure2D.Obstructed : route.Reason
        : PathFailure2D.None;
    [JsonIgnore] public CollisionTarget2D? Blocker => Checked() is { } route ? route.Obstruction ?? route.Blocker : null;
    [JsonIgnore] public ReadOnlySpan<Vector2> Remaining =>
        Checked() is { } route ? CollectionsMarshal.AsSpan(route.Points)[route.Next..] : [];
}

public static class PathWalkExtensions
{
    /// <summary>Opt in to walking the best reachable prefix of a failed search.</summary>
    public static void TakeClosest(this ref PathWalk2D walk)
    {
        if (walk.Checked() is not { Status: WalkStatus2D.Blocked, Obstruction: null } || walk.Remaining.IsEmpty)
            throw new InvalidOperationException("Find a partial route with at least one waypoint first.");
        PathWalk2D.Edit(ref walk).Status = WalkStatus2D.Walking;
    }
}

public sealed partial class CollisionSpace2D
{
    // A diagonal sweep must be safe for every possible X-then-Y staircase,
    // including a single large step. Expand the mover across both axes and
    // retain its round corners. Touching the boundary is a legal endpoint.
    internal readonly struct PathProbe
    {
        private readonly CollisionSpace2D space;
        private readonly Entry mover;
        private readonly uint mask;
        private List<Entry>? Nearby { get; init; }
        internal CollisionBody2D Body => mover.Body!;

        internal PathProbe(CollisionSpace2D space, string id, ReadOnlySpan<string> ignore)
        {
            space.Sync();
            this.space = space;
            mover = space.Find(id);
            mask = space.GetRule(mover.Layer).Blocks;
            foreach (var name in ignore) mask &= ~space.GetRule(name).Bit;
            if (!mover.Enabled) mask = 0;
        }

        // Borrow the grid's result for all outgoing edges. Finish those checks
        // before the next grid query, which reuses the same candidate list.
        internal PathProbe Around(Vector2 min, Vector2 max)
        {
            if (mask == 0) return this;
            var shape = CollisionShape.At(min, Body.Size ?? default, Body.Radius ?? 0);
            return this with { Nearby = space.grid.Find(shape, max - min) };
        }

        // Follow knows the exact tick displacement, so only the two sweeps
        // performed by Move matter. Find must allow every possible staircase.
        internal CollisionTarget2D? MoveBlocker(Vector2 from, Vector2 to)
        {
            if (from.X == to.X || from.Y == to.Y) return Blocker(from, to);
            Vector2 bend = new(to.X, from.Y);
            return Blocker(from, bend) ?? Blocker(bend, to);
        }

        internal CollisionTarget2D? Blocker(Vector2 from, Vector2 to)
        {
            if (mask == 0) return null;
            var a = CollisionShape.At(from, Body.Size ?? default, Body.Radius ?? 0);
            var b = CollisionShape.At(to, Body.Size ?? default, Body.Radius ?? 0);
            CollisionTarget2D? hit = null;
            double left = Math.Min(a.Left, b.Left), right = Math.Max(a.Right, b.Right);
            double top = Math.Min(a.Top, b.Top), bottom = Math.Max(a.Bottom, b.Bottom);
            foreach (var wall in Nearby ?? space.grid.Find(a, to - from))
            {
                if (wall == mover || !wall.Enabled || (mask & space.GetRule(wall.Layer).Bit) == 0) continue;
                var obstacle = wall.Shape;
                double dx = Math.Max(left - obstacle.Right, obstacle.Left - right);
                double dy = Math.Max(top - obstacle.Bottom, obstacle.Top - bottom);
                double radius = (double)a.Radius + obstacle.Radius;
                if (dx >= radius || dy >= radius) continue;
                if (dx > 0 && dy > 0 && dx * dx + dy * dy >= radius * radius) continue;
                var target = wall.Target;
                if (hit == null || Earlier(target, hit.Value)) hit = target;
            }
            return hit;

            static bool Earlier(CollisionTarget2D a, CollisionTarget2D b) => a.Tile is int tile
                ? b.Tile == null || tile < b.Tile
                : b.Tile == null && string.CompareOrdinal(a.Entity, b.Entity) < 0;
        }
    }

    /// <summary>Set velocity only. Call Move with the same seconds, then Follow again to observe arrival.</summary>
    public WalkStatus2D Follow(string id, ref PathWalk2D walk, float speed, float seconds)
    {
        if (!Positive(speed)) throw new ArgumentOutOfRangeException(nameof(speed));
        if (!Positive(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        var route = walk.Checked();
        var probe = new PathProbe(this, id, []);
        var body = probe.Body;
        body.Velocity = default;
        if (route == null || route.Status != WalkStatus2D.Walking && route.Obstruction == null)
            return walk.Status;

        PathWalk2D.Edit(ref walk);
        Vector2 here = body.Center;
        route.Advance(here);
        route.Obstruction = null;
        if (route.Next == route.Points.Count) return route.Status = WalkStatus2D.Arrived;

        Vector2 velocity = StepVelocity(here, route.Points[route.Turn], speed, seconds);
        Vector2 end = here + velocity * seconds;
        var blocker = probe.MoveBlocker(here, end);
        if (blocker != null && route.Next < route.Turn)
        {
            // A long X-first step may cross an obstacle outside the individual
            // diagonal edges. Fall back to the first checked edge for this tick.
            velocity = StepVelocity(here, route.Points[route.Next], speed, seconds);
            end = here + velocity * seconds;
            blocker = probe.MoveBlocker(here, end);
        }
        if (blocker != null)
        {
            route.Obstruction = blocker;
            return route.Status = WalkStatus2D.Blocked;
        }
        if (end == here) throw new ArgumentOutOfRangeException(nameof(speed), "Step too small at this coordinate.");
        body.Velocity = velocity;
        return route.Status = WalkStatus2D.Walking;
    }

    private static Vector2 StepVelocity(Vector2 here, Vector2 next, float speed, float seconds)
    {
        double dx = (double)next.X - here.X, dy = (double)next.Y - here.Y;
        double scale = Math.Min(1d / seconds, speed / Math.Sqrt(dx * dx + dy * dy));
        return new(Axis(here.X, next.X, dx), Axis(here.Y, next.Y, dy));

        float Axis(float start, float goal, double delta)
        {
            // Move multiplies in float. Even a capped speed can round one ULP past a corner.
            float value = (float)(delta * scale);
            while (delta > 0 ? start + value * seconds > goal : start + value * seconds < goal)
                value = delta > 0 ? MathF.BitDecrement(value) : MathF.BitIncrement(value);
            return value;
        }
    }
}
