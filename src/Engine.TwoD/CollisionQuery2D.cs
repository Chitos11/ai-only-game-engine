using System.Globalization;
using System.Numerics;
using Engine.Core;

namespace Engine.TwoD;

/// <summary>Optional adapter for GameCli.Collision. No window or rendering dependency.</summary>
public static class CollisionQuery2D
{
    public static object Read<T>(Simulation<T> game, IReadOnlyDictionary<string, string> options)
    {
        var space = CollisionSpace2D.For(game.World);
        string? id = options.GetValueOrDefault("--entity"), layer = options.GetValueOrDefault("--layer");
        if (options.TryGetValue("--ray", out string? ray))
        {
            if (id != null || options.ContainsKey("--from") || options.ContainsKey("--limit"))
                throw new ArgumentException("Use --entity and pagination separately from --ray.");
            var xy = ray.Split(',');
            if (xy.Length != 4) throw new ArgumentException("Expected --ray x,y,dx,dy.");
            Vector2 origin = new(Number(xy[0]), Number(xy[1])), delta = new(Number(xy[2]), Number(xy[3]));
            string? exclude = options.GetValueOrDefault("--exclude");
            var hit = space.Raycast(origin, delta, layer, exclude);
            var excluded = hit == null && layer != null ? space.Raycast(origin, delta, null, exclude) : null;
            return new { ok = true, game.Tick, hash = game.StateHash(), layer, hit = Describe(hit),
                excluded = Describe(excluded), reason = excluded.HasValue ? "layer" : null };
        }

        if (id == null || options.ContainsKey("--exclude"))
            throw new ArgumentException("Use --entity ID or --ray x,y,dx,dy [--exclude ID].");
        int from = Integer("--from", 0), limit = Integer("--limit", 100);
        if (limit < 1) throw new ArgumentException("--limit must be positive.");
        var contacts = new List<CollisionTarget2D>();
        var overlaps = new List<CollisionTarget2D>();
        space.Inspect(id, layer, contacts, overlaps);
        var values = game.Components.Inspect(game.World, id, CollisionSpace2D.BodyName);
        return new { ok = true, game.Tick, hash = game.StateHash(), entity = id,
            body = values.Entities[0].Components[CollisionSpace2D.BodyName], move = space.LastMove(id),
            contacts = Page(contacts), overlaps = Page(overlaps) };

        object Page(IReadOnlyList<CollisionTarget2D> list)
        {
            var items = list.Skip(from).Take(limit).ToArray();
            int total = list.Count, remaining = Math.Max(0, total - from - items.Length);
            return new { total, from, limit, remaining, next = remaining > 0 ? $"--from {from + items.Length} --limit {limit}" : null, items };
        }
        int Integer(string key, int fallback) => !options.TryGetValue(key, out string? value) ? fallback :
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) ? number :
            throw new ArgumentException($"{key} must be a non-negative integer.");
    }

    private static float Number(string text) =>
        float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
            ? value : throw new ArgumentException("Expected finite coordinates in --ray x,y,dx,dy.");

    private static object? Describe(CollisionHit2D? hit) => hit is { } h ? new
    {
        h.Target, point = new { h.Point.X, h.Point.Y }, normal = new { h.Normal.X, h.Normal.Y }, h.Fraction
    } : null;
}
