using System.Numerics;

namespace Engine.TwoD;

// A box has a rectangular core and zero radius. A disk has a point core.
// Expanding one core by the other's half-extents gives a rounded rectangle.
internal readonly record struct CollisionShape(Rect2D Core, float Radius, Vector2? Center = null)
{
    // Use the original center throughout. Reconstructing an edge from a
    // rounded float origin plus a width can turn contact into penetration.
    public double Left => Center is { } c ? (double)c.X - Core.Width / 2 : Core.X;
    public double Right => Center is { } c ? (double)c.X + Core.Width / 2 : Core.Right;
    public double Top => Center is { } c ? (double)c.Y - Core.Height / 2 : Core.Y;
    public double Bottom => Center is { } c ? (double)c.Y + Core.Height / 2 : Core.Bottom;

    public static CollisionShape Of(CollisionBody2D body) => At(body.Center, body.Size ?? default, body.Radius ?? 0);
    public static CollisionShape At(Vector2 center, Vector2 size, float radius) =>
        new(new(center.X - size.X / 2, center.Y - size.Y / 2, size.X, size.Y), radius, center);

    // Entity faces come from a center and a half size. Tiles store a
    // corner and a full size, including the addition for Right / Bottom.
    public const double FaceMargin = 1.0 / 32768;
    public double Error(bool x)
    {
        double length = x ? Core.Width : Core.Height;
        double scale = Center is { } c ? Math.Abs((double)(x ? c.X : c.Y)) + length / 2 + Radius
            : Math.Abs((double)(x ? Core.X : Core.Y)) + length;
        return scale / (1 << 23) + float.Epsilon;
    }

    private double Error(CollisionShape other, bool x) => Error(x) + other.Error(x);

    private double Gap(CollisionShape other, bool x) => x
        ? Math.Max(Left - other.Right, other.Left - Right)
        : Math.Max(Top - other.Bottom, other.Top - Bottom);

    public bool Intersects(CollisionShape other, bool inclusive = false) =>
        Intersects(other, Gap(other, true), Gap(other, false), inclusive);

    // A path edge spans every possible X-then-Y staircase in its bounds.
    public bool PathIntersects(CollisionShape end, CollisionShape other) =>
        Intersects(other, Math.Max(Math.Min(Left, end.Left) - other.Right, other.Left - Math.Max(Right, end.Right)),
            Math.Max(Math.Min(Top, end.Top) - other.Bottom, other.Top - Math.Max(Bottom, end.Bottom)), false);

    private bool Intersects(CollisionShape other, double x, double y, bool inclusive)
    {
        double r = (double)Radius + other.Radius;
        double ex = Error(other, true), ey = Error(other, false);
        double mx = ex + 2 * FaceMargin, my = ey + 2 * FaceMargin;
        if (r == 0)
            return inclusive ? x <= mx && y <= my : x < -mx && y < -my;

        // The leading arc of a circle may already reach the next tile
        // while its center still projects onto the previous tile.
        if (Radius == 0 || other.Radius == 0)
        {
            if (!inclusive && (x > 0 && x >= r - mx || y > 0 && y >= r - my)) return false;
            if (inclusive && (y <= ey && Math.Abs(x - r) <= mx || x <= ex && Math.Abs(y - r) <= my))
                return true;
        }
        // Only rounding uncertainty belongs in a curved distance.
        x = Math.Max(0, x + (inclusive ? -ex : ex));
        y = Math.Max(0, y + (inclusive ? -ey : ey));
        return inclusive ? x * x + y * y <= r * r : x * x + y * y < r * r;
    }

    public bool OnFlatFace(CollisionShape wall, bool horizontal) =>
        wall.Radius == 0 && Math.Abs(Gap(wall, !horizontal) - Radius) <= Error(wall, !horizontal) + 2 * FaceMargin &&
        Gap(wall, horizontal) <= Error(wall, horizontal);

    // Keep the exact stop at the circular cross-section for an oblique
    // approach. The caller can ignore a lip only during a slide.
    public bool Stop(CollisionShape obstacle, float start, float end, bool horizontal, bool positive,
        out float at, out bool lip)
    {
        double radius = (double)Radius + obstacle.Radius;
        double gap = Gap(obstacle, !horizontal), error = Error(obstacle, !horizontal);
        at = 0;
        lip = false;
        if (gap + error + (radius == 0 ? 2 * FaceMargin : 0) >= radius) return false;
        if (gap > 0 && obstacle.Radius == 0 && gap + error + 2 * FaceMargin >= radius) lip = true;
        double half = (horizontal ? Core.Width : Core.Height) / 2;
        double near = horizontal ? obstacle.Left : obstacle.Top;
        double far = horizontal ? obstacle.Right : obstacle.Bottom;
        double reach = half + (gap <= 0 ? radius : Math.Sqrt((radius - gap) * (radius + gap)));
        double boundary = positive ? near - reach : far + reach;
        at = (float)boundary;
        // Round toward free space even when the boundary falls between floats.
        if (positive && at > boundary) at = MathF.BitDecrement(at);
        if (!positive && at < boundary) at = MathF.BitIncrement(at);
        // Contact may round just beyond the stop, especially after X has
        // moved. Keep blocking motion into the wall, never motion away.
        if (positive ? start > at : start < at)
        {
            if (positive != (start < (near + far) / 2) || Intersects(obstacle)) return false;
        }
        return positive ? end >= at : end <= at;
    }

    private double CastRectangle(CollisionShape moving, Vector2 delta, bool ray, out Vector2 normal)
    {
        var origin = moving.Center!.Value;
        double left = Left - moving.Core.Width / 2, right = Right + moving.Core.Width / 2;
        double top = Top - moving.Core.Height / 2, bottom = Bottom + moving.Core.Height / 2;
        normal = default;
        if (ray && origin.X > left && origin.X < right && origin.Y > top && origin.Y < bottom) return 0;
        if (delta == default) return double.PositiveInfinity;
        double enter = double.NegativeInfinity, exit = double.PositiveInfinity;
        double rayStart = 0, rayEnd = 1, entryMargin = 0;
        bool horizontal = false;
        if (!Clip(origin.X, delta.X, left, right, Error(true), moving.Error(true), true) ||
            !Clip(origin.Y, delta.Y, top, bottom, Error(false), moving.Error(false), false)) return double.PositiveInfinity;
        if (ray)
        {
            // A ray leaving or following a face can have an exit at zero
            // but an entry behind it. Only forgive rounding on the entry axis.
            if (rayStart > rayEnd || enter < -entryMargin) return double.PositiveInfinity;
            enter = Math.Clamp(enter, 0, 1);
        }
        else if (enter < 0 || enter > 1 || enter >= exit) return double.PositiveInfinity;
        normal = horizontal ? new(delta.X > 0 ? -1 : 1, 0) : new(0, delta.Y > 0 ? -1 : 1);
        return enter;

        bool Clip(double p, double speed, double min, double max, double error, double extra, bool alongX)
        {
            double bound = error + extra + (ray ? 0 : 2 * FaceMargin);
            if (speed == 0)
                return ray ? p >= min - bound && p <= max + bound : p > min + bound && p < max - bound;
            if (!ray)
            {
                if (Math.Abs(p - min) <= bound) p = min;
                else if (Math.Abs(p - max) <= bound) p = max;
            }
            double near = ((speed > 0 ? min : max) - p) / speed;
            double far = ((speed > 0 ? max : min) - p) / speed;
            double margin = ray ? error / Math.Abs(speed) : 0;
            if (near > enter)
            {
                enter = near;
                horizontal = alongX;
                entryMargin = margin;
            }
            exit = Math.Min(exit, far);
            if (ray)
            {
                // Relax only the test for crossing a rounded seam. Keep
                // the unexpanded entry time for distances and ties.
                rayStart = Math.Max(rayStart, near - margin);
                rayEnd = Math.Min(rayEnd, far + margin);
            }
            return true;
        }
    }

    public double Cast(CollisionShape moving, Vector2 delta, out Vector2 normal)
    {
        normal = default;
        var half = new Vector2(moving.Core.Width, moving.Core.Height) / 2;
        bool ray = half == Vector2.Zero && moving.Radius == 0;
        if (!ray && moving.Intersects(this)) return 0;
        double r = (double)Radius + moving.Radius;
        if (r == 0) return CastRectangle(moving, delta, ray, out normal);

        var origin = moving.Center!.Value;
        double left = Left - half.X, right = Right + half.X;
        double top = Top - half.Y, bottom = Bottom + half.Y;
        double x = origin.X, y = origin.Y, dx = delta.X, dy = delta.Y;
        double ax = x - Math.Clamp(x, left, right), ay = y - Math.Clamp(y, top, bottom);
        bool inside = ax * ax + ay * ay < r * r;
        if (ray && inside) return 0;
        if (delta == default) return double.PositiveInfinity;
        if (!ray && (Radius == 0 || moving.Radius == 0))
        {
            // A slide requires separation along the fixed axis. Inside
            // the core's span even a very small circle can enter a face.
            if (dx == 0 && ax != 0 && Math.Abs(ax) >= r - Error(moving, true) - 2 * FaceMargin ||
                dy == 0 && ay != 0 && Math.Abs(ay) >= r - Error(moving, false) - 2 * FaceMargin)
                return double.PositiveInfinity;
        }
        // A position just inside the exact arc can still be a contact.
        // Only a cast into that surface hits at the start.
        if (inside)
        {
            if (ax * dx + ay * dy >= 0) return double.PositiveInfinity;
            normal = Vector2.Normalize(new((float)ax, (float)ay));
            return 0;
        }
        double best = double.PositiveInfinity;
        double length2 = dx * dx + dy * dy;
        Vector2 direction = default;
        if (dx != 0)
        {
            double t = ((dx > 0 ? left - r : right + r) - x) / dx;
            if (t >= 0 && t <= 1 && EntersFace(t, y, dy, top, bottom))
            {
                best = t;
                direction = new(dx > 0 ? -1 : 1, 0);
            }
        }
        if (dy != 0)
        {
            double t = ((dy > 0 ? top - r : bottom + r) - y) / dy;
            if (t >= 0 && t <= 1 && t < best && EntersFace(t, x, dx, left, right))
            {
                best = t;
                direction = new(0, dy > 0 ? -1 : 1);
            }
        }
        Corner(left, top, -1, -1);
        Corner(left, bottom, -1, 1);
        Corner(right, top, 1, -1);
        Corner(right, bottom, 1, 1);
        normal = direction;
        return best;

        // Joins between a straight face and an arc have closed ends.
        static bool EntersFace(double t, double start, double speed, double min, double max)
        {
            if (speed == 0) return min <= start && start <= max;
            double enter = ((speed > 0 ? min : max) - start) / speed;
            double exit = ((speed > 0 ? max : min) - start) / speed;
            return t >= enter && t <= exit;
        }

        void Corner(double cx, double cy, int sx, int sy)
        {
            double u = x - cx, v = y - cy;
            double cross = u * dy - v * dx;
            double discriminant = r * r * length2 - cross * cross;
            if (discriminant < 0 || discriminant == 0 && !ray) return;
            double t = (-(u * dx + v * dy) - Math.Sqrt(discriminant)) / length2;
            if (t < 0 || t > 1 || t >= best) return;
            double nx = u + t * dx, ny = v + t * dy;
            if (nx * sx < 0 || ny * sy < 0) return;
            best = t;
            direction = new((float)(nx / r), (float)(ny / r));
        }
    }

    public Vector2 ContactPoint(Vector2 center, Vector2 normal)
    {
        if (normal == Vector2.Zero) return center;
        if (Radius != 0) return new Vector2(Core.X, Core.Y) + normal * Radius;
        return new((float)Math.Clamp(center.X, Left, Right), (float)Math.Clamp(center.Y, Top, Bottom));
    }
}
