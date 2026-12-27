using System.Numerics;

namespace Engine.TwoD;

// A box has a rectangular core and zero radius. A disk has a point core.
// Expanding one core by the other's half-extents gives a rounded rectangle.
internal readonly record struct CollisionShape(Rect2D Core, float Radius, Vector2? Center = null)
{
    // Retain the original center for rounded sweeps. Reconstructing it from
    // float box edges can put the second axis just inside a curved obstacle.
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
        if (r == 0)
        {
            var b = other.Core;
            return inclusive ? Core.X <= b.Right && Core.Right >= b.X && Core.Y <= b.Bottom && Core.Bottom >= b.Y
                             : Core.Overlaps(b);
        }
        double x = Math.Max(0, Math.Max(Left - other.Right, other.Left - Right));
        double y = Math.Max(0, Math.Max(Top - other.Bottom, other.Top - Bottom));
        double distance2 = x * x + y * y;
        if (!inclusive) return distance2 < r * r;
        // A stopped body can be one rounding step short of exact tangency.
        return distance2 <= r * r || AtBoundary(other) || other.AtBoundary(this);
    }

    private bool AtBoundary(CollisionShape other)
    {
        if (Center is not { } c) return false;
        return Stop(other, c.X, c.X, true, Right <= other.Left, out _) ||
               Stop(other, c.Y, c.Y, false, Bottom <= other.Top, out _);
    }

    // Match BoxBody2D's single-precision edges exactly. For a rounded end, take
    // the circular cross-section at the fixed perpendicular offset.
    public bool Stop(CollisionShape obstacle, float start, float end, bool horizontal, bool positive, out float at)
    {
        var a = Core;
        var b = obstacle.Core;
        double radius = (double)Radius + obstacle.Radius;
        at = 0;
        float half = (horizontal ? a.Width : a.Height) / 2;
        if (radius == 0)
        {
            if (horizontal ? a.Y >= b.Bottom || a.Bottom <= b.Y : a.X >= b.Right || a.Right <= b.X)
                return false;
            at = positive ? (horizontal ? b.X : b.Y) - half : (horizontal ? b.Right : b.Bottom) + half;
        }
        else
        {
            double gap = horizontal ? Math.Max(Top - obstacle.Bottom, obstacle.Top - Bottom)
                                    : Math.Max(Left - obstacle.Right, obstacle.Left - Right);
            if (gap >= radius) return false;
            double near = horizontal ? obstacle.Left : obstacle.Top;
            double far = horizontal ? obstacle.Right : obstacle.Bottom;
            double reach = half + (gap <= 0 ? radius : Math.Sqrt((radius - gap) * (radius + gap)));
            double boundary = positive ? near - reach : far + reach;
            at = (float)boundary;
            // Land on the free side even when the exact boundary lies between two floats.
            if (positive && at > boundary) at = MathF.BitDecrement(at);
            if (!positive && at < boundary) at = MathF.BitIncrement(at);
        }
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
        Vector2 direction = default;
        if (dx != 0)
        {
            double t = ((dx > 0 ? left - r : right + r) - x) / dx;
            double ordinate = y + t * dy;
            if (t >= 0 && t <= 1 && ordinate >= top && ordinate <= bottom)
            {
                best = t;
                direction = new(dx > 0 ? -1 : 1, 0);
            }
        }
        if (dy != 0)
        {
            double t = ((dy > 0 ? top - r : bottom + r) - y) / dy;
            double abscissa = x + t * dx;
            if (t >= 0 && t <= 1 && t < best && abscissa >= left && abscissa <= right)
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

        void Corner(double cx, double cy, int sx, int sy)
        {
            double u = x - cx, v = y - cy;
            double cross = u * dy - v * dx;
            double discriminant = r * r * length2 - cross * cross;
            if (discriminant < 0) return;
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
