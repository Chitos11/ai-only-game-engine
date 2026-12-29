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

/// <summary>Keep one default-initialized field per actor. Copies of an active walk share its route.</summary>
public readonly struct PathWalk2D
{
    internal sealed class Route
    {
        public Vector2 Goal { get; set; }
        public WalkStatus2D Status { get; set; }
        public PathFailure2D Reason { get; set; }
        public CollisionTarget2D? Blocker { get; set; }
        public List<Vector2> Points { get; set; } = [];
        public int Next { get; set; }
    }

    [JsonInclude] internal Route? Saved { get; }
    [JsonConstructor]
    internal PathWalk2D(Route? saved) => Saved = saved;

    [JsonIgnore] public Vector2 Goal => Saved?.Goal ?? default;
    [JsonIgnore] public WalkStatus2D Status => Saved?.Status ?? WalkStatus2D.Idle;
    [JsonIgnore] public PathFailure2D Reason => Saved?.Reason ?? PathFailure2D.None;
    [JsonIgnore] public CollisionTarget2D? Blocker => Saved?.Blocker;
    [JsonIgnore] public ReadOnlySpan<Vector2> Remaining =>
        Saved is { } route ? CollectionsMarshal.AsSpan(route.Points)[route.Next..] : [];
}

public static class PathWalkExtensions
{
    /// <summary>Opt in to walking the best reachable prefix of a failed search.</summary>
    public static void TakeClosest(this ref PathWalk2D walk)
    {
        if (walk.Saved is not { Status: WalkStatus2D.Blocked } route ||
            route.Reason == PathFailure2D.Obstructed || walk.Remaining.IsEmpty)
            throw new InvalidOperationException("Find a partial route with at least one waypoint first.");
        route.Status = WalkStatus2D.Walking;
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
        var probe = new PathProbe(this, id, []);
        var body = probe.Body;
        body.Velocity = default;
        if (walk.Saved is not { Status: WalkStatus2D.Walking } route) return walk.Status;

        Vector2 here = body.Center;
        while (route.Next < route.Points.Count && here == route.Points[route.Next]) route.Next++;
        if (route.Next == route.Points.Count) return route.Status = WalkStatus2D.Arrived;
        Vector2 next = route.Points[route.Next];
        double dx = (double)next.X - here.X, dy = (double)next.Y - here.Y;
        double scale = Math.Min(1d / seconds, speed / Math.Sqrt(dx * dx + dy * dy));
        Vector2 velocity = new(Axis(here.X, next.X, dx), Axis(here.Y, next.Y, dy));
        Vector2 end = here + velocity * seconds;
        if (probe.Blocker(here, end) is { } blocker)
        {
            route.Blocker = blocker;
            route.Reason = PathFailure2D.Obstructed;
            return route.Status = WalkStatus2D.Blocked;
        }
        if (end == here) throw new ArgumentOutOfRangeException(nameof(speed), "Step too small at this coordinate.");
        body.Velocity = velocity;
        return WalkStatus2D.Walking;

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
