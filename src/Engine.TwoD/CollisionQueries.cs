using System.Numerics;

namespace Engine.TwoD;

public sealed partial class CollisionSpace2D
{
    public CollisionHit2D? Raycast(Vector2 origin, Vector2 delta, string? layer = null, string? exclude = null) =>
        Cast(origin, default, 0, delta, layer, exclude);

    public CollisionHit2D? CastBox(Vector2 center, Vector2 size, Vector2 delta, string? layer = null, string? exclude = null) =>
        Cast(center, Box(size), 0, delta, layer, exclude);

    public CollisionHit2D? CastCircle(Vector2 center, float radius, Vector2 delta, string? layer = null, string? exclude = null) =>
        Cast(center, default, Circle(radius), delta, layer, exclude);

    /// <summary>Write the first matches in stable order. The return value includes matches beyond the buffer.</summary>
    public int OverlapBox(Vector2 center, Vector2 size, Span<CollisionTarget2D> results,
        string? layer = null, string? exclude = null) =>
        Overlap(center, Box(size), 0, results, layer, exclude);

    public int OverlapCircle(Vector2 center, float radius, Span<CollisionTarget2D> results,
        string? layer = null, string? exclude = null) =>
        Overlap(center, default, Circle(radius), results, layer, exclude);

    private static Vector2 Box(Vector2 size) => Positive(size.X) && Positive(size.Y) ? size :
        throw new ArgumentOutOfRangeException(nameof(size));

    private static float Circle(float radius) => Positive(radius) ? radius :
        throw new ArgumentOutOfRangeException(nameof(radius));

    private List<int> Candidates(CollisionShape shape, Vector2 delta, string? layer)
    {
        Sync();
        if (layer != null) GetRule(layer);
        return grid.Find(entries.Count, shape, delta);
    }

    private static bool Include(Entry e, string? layer, string? exclude) =>
        e.Enabled && (layer == null || e.Layer == layer) && (exclude == null || e.Id.Entity != exclude);

    private int Overlap(Vector2 center, Vector2 size, float radius, Span<CollisionTarget2D> results,
        string? layer, string? exclude)
    {
        if (!Finite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        var shape = CollisionShape.At(center, size, radius);
        int count = 0;
        foreach (int i in Candidates(shape, default, layer))
        {
            var entry = entries[i];
            if (!Include(entry, layer, exclude)) continue;
            NarrowPhaseTests++;
            if (!shape.Intersects(entry.Shape)) continue;
            if (count < results.Length) results[count] = entry.Target;
            count++;
        }
        return count;
    }

    private CollisionHit2D? Cast(Vector2 center, Vector2 size, float radius, Vector2 delta, string? layer, string? exclude)
    {
        if (!Finite(center) || !Finite(center + delta)) throw new ArgumentException("Expected a finite cast segment.");
        var shape = CollisionShape.At(center, size, radius);
        double nearest = double.PositiveInfinity;
        CollisionHit2D? result = null;
        foreach (int i in Candidates(shape, delta, layer))
        {
            var entry = entries[i];
            if (!Include(entry, layer, exclude)) continue;
            NarrowPhaseTests++;
            var obstacle = entry.Shape;
            double t = obstacle.Cast(center, delta, size / 2, radius, out var normal);
            if (t >= nearest) continue;
            nearest = t;
            Vector2 at = new((float)(center.X + t * delta.X), (float)(center.Y + t * delta.Y));
            result = new(entry.Target, obstacle.ContactPoint(at, normal), normal, (float)t);
            if (t == 0) break;
        }
        return result;
    }
}
