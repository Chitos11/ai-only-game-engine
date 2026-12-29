using System.Globalization;
using System.Numerics;
using Engine.Core;

namespace Engine.TwoD;

/// <summary>Opt-in adapter for the path command. A query uses its own walk, never the actor's storage.</summary>
public static class PathQuery2D
{
    public static object Read<T>(Simulation<T> game, IReadOnlyDictionary<string, string> options,
        Pathfinder2D finder, Func<Entity, PathWalk2D>? saved = null)
    {
        if (!options.TryGetValue("--entity", out string? id) || string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Use --entity ID for an entity with a collision body.");
        if (!options.TryGetValue("--goal", out string? text) || text.Split(',') is not [var x, var y] ||
            !Number(x, out float gx) || !Number(y, out float gy))
            throw new ArgumentException("Use --goal x,y with two finite world coordinates.");
        Vector2 goal = new(gx, gy);
        int from = Integer("--from", 0, 0), limit = Integer("--limit", 100, 1);
        int budget = Integer("--max-visited", int.MaxValue, 1);
        var ignore = options.TryGetValue("--ignore", out string? layers) ? layers.Split(',') : [];
        PathWalk2D planned = default;
        PathResult2D result;
        try
        {
            result = finder.Find(CollisionSpace2D.For(game.World), id, goal, ref planned, budget, ignore);
        }
        catch (KeyNotFoundException e)
        {
            throw new ArgumentException($"{e.Message} Choose --entity ID with an engine.collision body.", e);
        }
        catch (ArgumentException e) when (ignore.Length > 0)
        {
            throw new ArgumentException($"{e.Message} Use declared layer names in --ignore layer,layer.", e);
        }

        var actor = game.World.Find(id);
        var walk = saved != null ? saved(actor) : actor.Has<PathWalk2D>() ? actor.Get<PathWalk2D>() : default;
        return new
        {
            ok = true, game.Tick, hash = game.StateHash(), entity = id, goal = Point(goal),
            grid = new { finder.Columns, finder.Rows, finder.CellSize, origin = Point(finder.Origin), finder.Diagonals },
            result.Found, result.Cost, result.Visited, result.Reason, result.Blocker, result.Truncated,
            closest = result.Closest is { } cell ? Point(cell) : null,
            path = Page(planned.Remaining),
            walk = walk.Status == WalkStatus2D.Idle ? null : new
            {
                goal = Point(walk.Goal), walk.Status, walk.Reason, walk.Blocker, remaining = Page(walk.Remaining)
            }
        };

        static object Point(Vector2 p) => new { p.X, p.Y };
        static bool Number(string text, out float value) =>
            float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

        int Integer(string key, int fallback, int minimum) =>
            !options.TryGetValue(key, out string? value) ? fallback :
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n >= minimum ? n :
            throw new ArgumentException($"Use {key} with an integer from {minimum} to {int.MaxValue}.");

        object Page(ReadOnlySpan<Vector2> points)
        {
            int total = points.Length, count = Math.Clamp(total - from, 0, limit);
            var items = new object[count];
            for (int i = 0; i < count; ++i) items[i] = Point(points[from + i]);
            int remaining = Math.Max(0, total - from - count);
            string? next = remaining > 0 ? $"--from {from + count} --limit {limit}" : null;
            return new { total, from, limit, remaining, next, items };
        }
    }
}
