using System.Numerics;

namespace Engine.ThreeD;

// A box has zero radius. A sphere has a point core. In relative space
// two moving shapes reduce to a point against a box with rounded edges.
internal readonly record struct CollisionShape(Vector3 Center, Vector3 Size, float Radius)
{
    public Vector3 Extent => Radius == 0 ? Size * .5f : new(Radius);

    public static CollisionShape Of(CollisionBody3D body) => new(body.Center, body.Size ?? default, body.Radius ?? 0);

    private double Half(CollisionShape other, int axis) => ((double)Size[axis] + other.Size[axis]) * .5;

    // A face is reconstructed from two independently rounded floats. Bound
    // the error using one float spacing at the scale of these inputs, even
    // when their difference is close to zero. The tree uses the same bound.
    public static double Roundoff(float center, float extent) =>
        (Math.Abs((double)center) + extent) / (1 << 23) + float.Epsilon;

    private double Gap(CollisionShape other, int axis)
    {
        double gap = Math.Abs((double)Center[axis] - other.Center[axis]) - Half(other, axis);
        if (Size == default && other.Size == default) return gap;
        double r = (double)Radius + other.Radius;
        double error = Roundoff(Center[axis], Extent[axis]) + Roundoff(other.Center[axis], other.Extent[axis]);
        // Treat a shared flat face as contact, not a shallow penetration.
        return Math.Abs(gap - r) <= error ? r : gap;
    }

    public bool Intersects(CollisionShape other, bool inclusive = false)
    {
        double x = Gap(other, 0), y = Gap(other, 1), z = Gap(other, 2);
        double r = (double)Radius + other.Radius;
        if (r == 0)
        {
            if (!inclusive) return x < 0 && y < 0 && z < 0;
            if (x <= 0 && y <= 0 && z <= 0) return true;
        }
        else
        {
            double distance = SquarePositive(x) + SquarePositive(y) + SquarePositive(z);
            if (!inclusive) return distance < r * r;
            if (distance <= r * r) return true;
        }
        // The nearest representable, non-penetrating stop may be just outside.
        // Accept only that position for contact, never for a strict overlap.
        return AtBoundary(other) || other.AtBoundary(this);
    }

    private static double SquarePositive(double x) => x <= 0 ? 0 : x * x;

    private bool AtBoundary(CollisionShape other)
    {
        for (int axis = 0; axis < 3; axis++)
            if (Stop(other, axis, Center[axis] < other.Center[axis], Center[axis], out _)) return true;
        return false;
    }

    public bool Stop(CollisionShape wall, int axis, bool positive, float end, out float at)
    {
        at = 0;
        double b = Gap(wall, (axis + 1) % 3), c = Gap(wall, (axis + 2) % 3);
        double reach = Half(wall, axis), r = (double)Radius + wall.Radius;
        if (r == 0)
        {
            if (b >= 0 || c >= 0) return false;
        }
        else
        {
            double perpendicular = SquarePositive(b) + SquarePositive(c);
            if (perpendicular >= r * r) return false;
            reach += Math.Sqrt(r * r - perpendicular);
        }
        double boundary = wall.Center[axis] + (positive ? -reach : reach);
        at = (float)boundary;
        if (positive && at > boundary) at = MathF.BitDecrement(at);
        if (!positive && at < boundary) at = MathF.BitIncrement(at);
        float start = Center[axis];
        // A neighboring slab can put the starting center just inside this
        // face. Allow an inward move to settle on the new outward-rounded stop.
        if (positive ? start > at : start < at)
        {
            if (positive != (start < wall.Center[axis]) || Gap(wall, axis) != r) return false;
        }
        return positive ? end >= at : end <= at;
    }

    // Sweep against the expanded core. Box entry and exit times must differ:
    // touching a corner while leaving another face is only a hit for a ray.
    public double Cast(CollisionShape moving, Vector3 delta, out Vector3 normal)
    {
        normal = default;
        bool ray = moving.Size == default && moving.Radius == 0;
        double r = (double)Radius + moving.Radius;
        if (moving.Intersects(this) || ray && OnSurface(moving, r)) return 0;
        if (delta == default) return double.PositiveInfinity;
        if (r != 0) return RoundedCast(moving, delta, r, ray, out normal);

        double enter = double.NegativeInfinity, exit = double.PositiveInfinity;
        double rayStart = 0, rayEnd = 1;
        int face = -1;
        for (int axis = 0; axis < 3; axis++)
        {
            double p = (double)moving.Center[axis] - Center[axis], d = delta[axis], half = Half(moving, axis);
            if (d == 0)
            {
                double gap = Gap(moving, axis);
                if (ray ? gap > 0 : gap >= 0) return double.PositiveInfinity;
                continue;
            }
            if (!ray && Gap(moving, axis) == 0) p = Math.CopySign(half, p);
            double near = d > 0 ? -half : half;
            double t = (near - p) / d;
            if (t > enter) { enter = t; face = axis; }
            double far = (-near - p) / d;
            if (ray)
            {
                // Only relax the test for a shared edge. Keep the actual entry
                // time and face for hit ordering and the returned point.
                double margin = Roundoff(Center[axis], Extent[axis]) / Math.Abs(d);
                rayStart = Math.Max(rayStart, t - margin);
                rayEnd = Math.Min(rayEnd, far + margin);
            }
            else exit = Math.Min(exit, far);
        }
        if (ray)
        {
            if (rayStart > rayEnd) return double.PositiveInfinity;
            enter = Math.Clamp(enter, 0, 1);
        }
        else if (enter < 0 || enter > 1 || enter >= exit) return double.PositiveInfinity;
        normal[face] = delta[face] > 0 ? -1 : 1;
        return enter;
    }

    private bool OnSurface(CollisionShape point, double radius)
    {
        double x = Gap(point, 0), y = Gap(point, 1), z = Gap(point, 2);
        return radius == 0 ? x <= 0 && y <= 0 && z <= 0 :
            SquarePositive(x) + SquarePositive(y) + SquarePositive(z) <= radius * radius;
    }

    private double RoundedCast(CollisionShape moving, Vector3 delta, double r, bool ray, out Vector3 normal)
    {
        // The closest feature can change at the six core planes. Within one
        // interval its squared distance is quadratic (face, edge or vertex).
        normal = default;
        Span<double> times = stackalloc double[8];
        times[0] = 0;
        times[1] = 1;
        int count = 2;
        for (int i = 0; i < 3; i++)
        {
            if (delta[i] == 0)
            {
                if (!ray && Gap(moving, i) >= r) return double.PositiveInfinity;
                continue;
            }
            double offset = (double)Center[i] - moving.Center[i], half = Half(moving, i);
            double a = (offset - half) / delta[i], b = (offset + half) / delta[i];
            if (a > 0 && a < 1) times[count++] = a;
            if (b > 0 && b < 1) times[count++] = b;
        }
        times[..count].Sort();
        Span<double> p = stackalloc double[3], d = stackalloc double[3];
        for (int j = 1; j < count; j++)
        {
            double start = times[j - 1], end = times[j];
            if (start == end) continue;
            double middle = (start + end) * .5;
            for (int i = 0; i < 3; i++)
            {
                double origin = (double)moving.Center[i] - Center[i];
                double sample = origin + middle * delta[i], half = Half(moving, i);
                bool outside = Math.Abs(sample) > half;
                p[i] = outside ? origin - Math.CopySign(half, sample) : 0;
                d[i] = outside ? delta[i] : 0;
            }
            double speed2 = d[0] * d[0] + d[1] * d[1] + d[2] * d[2];
            if (speed2 == 0) continue;
            double dot = p[0] * d[0] + p[1] * d[1] + p[2] * d[2];
            double x = p[1] * d[2] - p[2] * d[1];
            double y = p[2] * d[0] - p[0] * d[2];
            double z = p[0] * d[1] - p[1] * d[0];
            double disc = r * r * speed2 - (x * x + y * y + z * z);
            if (disc < 0 || disc == 0 && !ray) continue;
            double t = (-dot - Math.Sqrt(disc)) / speed2;
            if (t < start || t > end)
            {
                // Adjacent quadratics can round the same root to opposite
                // sides of a feature change, each outside its own interval.
                // Verify entry using the closest point in the interval before
                // clamping. A departing or merely tangent shape still misses.
                if (dot + start * speed2 >= 0) continue;
                double closest = Math.Min(end, -dot / speed2);
                double dx = p[0] + closest * d[0], dy = p[1] + closest * d[1], dz = p[2] + closest * d[2];
                double distance = dx * dx + dy * dy + dz * dz;
                if (distance > r * r || !ray && distance == r * r && closest < end) continue;
                t = Math.Clamp(t, start, end);
            }
            for (int i = 0; i < 3; i++) normal[i] = (float)((p[i] + t * d[i]) / r);
            return t;
        }
        return double.PositiveInfinity;
    }

    public Vector3 ContactPoint(Vector3 at, Vector3 normal)
    {
        if (normal == default) return at;
        if (Radius != 0) return Center + normal * Radius;
        return Vector3.Clamp(at, Center - Extent, Center + Extent);
    }
}
