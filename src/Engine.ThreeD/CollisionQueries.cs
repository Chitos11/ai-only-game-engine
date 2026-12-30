using System.Numerics;

namespace Engine.ThreeD;

public sealed partial class CollisionSpace3D
{
    public CollisionHit3D? Raycast(Vector3 origin, Vector3 delta, string? layer = null, string? exclude = null) =>
        Cast(origin, default, 0, delta, layer, exclude);

    public CollisionHit3D? CastBox(Vector3 center, Vector3 size, Vector3 delta, string? layer = null, string? exclude = null) =>
        Cast(center, Box(size), 0, delta, layer, exclude);

    public CollisionHit3D? CastSphere(Vector3 center, float radius, Vector3 delta, string? layer = null, string? exclude = null) =>
        Cast(center, default, Sphere(radius), delta, layer, exclude);

    /// <summary>Write the first matches in stable order. The return value includes matches beyond the buffer.</summary>
    public int OverlapBox(Vector3 center, Vector3 size, Span<CollisionTarget3D> results,
        string? layer = null, string? exclude = null) =>
        Overlap(center, Box(size), 0, results, layer, exclude);

    public int OverlapSphere(Vector3 center, float radius, Span<CollisionTarget3D> results,
        string? layer = null, string? exclude = null) =>
        Overlap(center, default, Sphere(radius), results, layer, exclude);

    private static Vector3 Box(Vector3 size) => Positive(size.X) && Positive(size.Y) && Positive(size.Z) ? size :
        throw new ArgumentOutOfRangeException(nameof(size));

    private static float Sphere(float radius) => Positive(radius) ? radius :
        throw new ArgumentOutOfRangeException(nameof(radius));

    private List<Entry> Candidates(CollisionShape shape, Vector3 delta, string? layer, string? exclude)
    {
        Sync();
        if (layer != null) GetRule(layer);
        if (exclude != null) Find(exclude);
        return tree.Find(shape, delta);
    }

    private bool Include(Entry entry, string? layer, string? exclude)
    {
        if (!entry.Enabled || exclude != null && entry.Id.Entity == exclude) return false;
        // A runtime edit to the candidate's layer must be checked before
        // filtering, or a misspelled wall would silently disappear.
        GetRule(entry.Layer);
        return layer == null || entry.Layer == layer;
    }

    private int Overlap(Vector3 center, Vector3 size, float radius, Span<CollisionTarget3D> results,
        string? layer, string? exclude)
    {
        if (!Finite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        var shape = new CollisionShape(center, size, radius);
        int count = 0;
        int tested = 0;
        try
        {
            foreach (var entry in Candidates(shape, default, layer, exclude))
            {
                if (!Include(entry, layer, exclude)) continue;
                tested++;
                if (!shape.Intersects(entry.Shape)) continue;
                if (count < results.Length) results[count] = entry.Target;
                count++;
            }
            return count;
        }
        finally
        {
            if (tested != 0) Interlocked.Add(ref narrowPhaseTests, tested);
        }
    }

    private CollisionHit3D? Cast(Vector3 center, Vector3 size, float radius, Vector3 delta, string? layer, string? exclude)
    {
        if (!Finite(center) || !Finite(center + delta)) throw new ArgumentException("Expected a finite cast segment.");
        var shape = new CollisionShape(center, size, radius);
        double nearest = double.PositiveInfinity;
        CollisionHit3D? result = null;
        int tested = 0;
        try
        {
            foreach (var entry in Candidates(shape, delta, layer, exclude))
            {
                if (!Include(entry, layer, exclude)) continue;
                tested++;
                var obstacle = entry.Shape;
                double t = obstacle.Cast(shape, delta, out var normal);
                if (t >= nearest) continue;
                nearest = t;
                Vector3 at = new((float)(center.X + t * delta.X), (float)(center.Y + t * delta.Y),
                    (float)(center.Z + t * delta.Z));
                result = new(entry.Target, obstacle.ContactPoint(at, normal), normal, (float)t);
                if (t == 0) break;
            }
            return result;
        }
        finally
        {
            if (tested != 0) Interlocked.Add(ref narrowPhaseTests, tested);
        }
    }
}
