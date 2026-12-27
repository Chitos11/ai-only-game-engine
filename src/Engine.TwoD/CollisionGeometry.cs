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

    public bool Intersects(CollisionShape other, bool inclusive = false)
    {
        double r = (double)Radius + other.Radius;
        double x = Math.Max(Left - other.Right, other.Left - Right);
        double y = Math.Max(Top - other.Bottom, other.Top - Bottom);
        // A stopped center can be one float short of exact contact. Only
        // accept the actual stop coordinate, never pad the overlap test.
        if (r == 0)
        {
            if (!inclusive) return x < 0 && y < 0;
            return x <= 0 && y <= 0 || AtBoundary(other) || other.AtBoundary(this);
        }
        x = Math.Max(0, x);
        y = Math.Max(0, y);
        double distance2 = x * x + y * y;
        return distance2 < r * r || inclusive && (distance2 == r * r || AtBoundary(other) || other.AtBoundary(this));
    }

    private bool AtBoundary(CollisionShape other)
    {
        if (Center is not { } c) return false;
        return Stop(other, c.X, c.X, true, Right <= other.Left, out _) ||
               Stop(other, c.Y, c.Y, false, Bottom <= other.Top, out _);
    }

    // A zero perpendicular gap is a slide for a box. For a rounded end
    // take the circular cross-section at the fixed perpendicular offset.
    public bool Stop(CollisionShape obstacle, float start, float end, bool horizontal, bool positive, out float at)
    {
        double radius = (double)Radius + obstacle.Radius;
        double gap = horizontal ? Math.Max(Top - obstacle.Bottom, obstacle.Top - Bottom)
                                : Math.Max(Left - obstacle.Right, obstacle.Left - Right);
        at = 0;
        if (gap >= radius) return false;
        double half = (horizontal ? Core.Width : Core.Height) / 2;
        double near = horizontal ? obstacle.Left : obstacle.Top;
        double far = horizontal ? obstacle.Right : obstacle.Bottom;
        double reach = half + (gap <= 0 ? radius : Math.Sqrt((radius - gap) * (radius + gap)));
        double boundary = positive ? near - reach : far + reach;
        at = (float)boundary;
        // Round toward free space even when the boundary falls between floats.
        if (positive && at > boundary) at = MathF.BitDecrement(at);
        if (!positive && at < boundary) at = MathF.BitIncrement(at);
        return positive ? start <= at && end >= at : start >= at && end <= at;
    }

    public double Cast(Vector2 origin, Vector2 delta, Vector2 half, float radius, out Vector2 normal)
    {
        double left = Left - half.X, right = Right + half.X;
        double top = Top - half.Y, bottom = Bottom + half.Y;
        double r = (double)Radius + radius;
        double x = origin.X, y = origin.Y, dx = delta.X, dy = delta.Y;
        double ax = x - Math.Clamp(x, left, right), ay = y - Math.Clamp(y, top, bottom);
        normal = default;
        if (r == 0 ? x > left && x < right && y > top && y < bottom : ax * ax + ay * ay < r * r)
            return 0;
        double best = double.PositiveInfinity;
        double length2 = dx * dx + dy * dy;
        if (length2 == 0) return best;
        bool ray = half == Vector2.Zero && radius == 0;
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
        if (r > 0)
        {
            Corner(left, top, -1, -1);
            Corner(left, bottom, -1, 1);
            Corner(right, top, 1, -1);
            Corner(right, bottom, 1, 1);
        }
        normal = direction;
        return best;

        // Compare times directly. Reconstructing the point with start + t * speed
        // can turn a simultaneous entry and exit into a hit at a sharp corner.
        // Rays and the joins between a straight face and an arc use closed ends.
        bool EntersFace(double t, double start, double speed, double min, double max)
        {
            bool closed = ray || r > 0;
            if (speed == 0) return closed ? min <= start && start <= max : min < start && start < max;
            double enter = ((speed > 0 ? min : max) - start) / speed;
            double exit = ((speed > 0 ? max : min) - start) / speed;
            return t >= enter && (closed ? t <= exit : t < exit);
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
