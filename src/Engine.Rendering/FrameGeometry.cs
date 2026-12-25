using System.Drawing;
using System.Numerics;

namespace Engine.Rendering;

/// <summary>Query geometry in logical pixels. Earlier commands are never culled by later ones.</summary>
public static class FrameGeometry
{
    private const float Rad = MathF.PI / 180;

    private static Vector2[] Corners(RectangleF b) =>
        [new(b.Left, b.Top), new(b.Right, b.Top), new(b.Right, b.Bottom), new(b.Left, b.Bottom)];

    private static Vector2[] Map(Vector2[] points, Matrix3x2 m)
    {
        for (int i = 0; i < points.Length; ++i) points[i] = Vector2.Transform(points[i], m);
        return points;
    }

    public static IEnumerable<Vector2[]> Clips(this DrawCommand command)
    {
        for (var layer = command.Layer; layer != null; layer = layer.Parent)
            if (layer.Clip is { } box) yield return Map(Corners(box), layer.World);
    }

    public static RectangleF Bounds(this DrawCommand command)
    {
        var m = command.World;
        Vector2 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        void Include(Vector2 p)
        {
            var point = Vector2.Transform(p, m);
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        if (command.Kind is Shape.Ellipse or Shape.RadialGradient or Shape.Arc)
        {
            var b = command.Box;
            var radius = new Vector2(b.Width, b.Height) * .5f;
            var center = new Vector2(b.X, b.Y) + radius;
            void At(float angle) => Include(center + radius * new Vector2(MathF.Cos(angle), MathF.Sin(angle)));
            At(command.Start * Rad);
            At((command.Start + command.Sweep) * Rad);
            // Extrema of a transformed ellipse in each screen direction.
            foreach (var angle in new[] { MathF.Atan2(m.M21 * radius.Y, m.M11 * radius.X),
                                         MathF.Atan2(m.M22 * radius.Y, m.M12 * radius.X) })
                foreach (float a in new[] { angle, angle + MathF.PI })
                    if (InSweep(command, a)) At(a);
        }
        else if (!command.Points.IsEmpty)
        {
            foreach (var point in command.Points.Span) Include(point.ToVector2());
        }
        else
        {
            var box = command.Box;
            box.Inflate(command.Stroke / 2, command.Stroke / 2);
            foreach (var p in Corners(box)) Include(p);
        }
        if (command.Stroke > 0 && command.Kind != Shape.Rectangle)
        {
            var padding = new Vector2(new Vector2(m.M11, m.M21).Length(), new Vector2(m.M12, m.M22).Length())
                * (command.Stroke / 2);
            min -= padding;
            max += padding;
        }
        return RectangleF.FromLTRB(min.X, min.Y, max.X, max.Y);
    }

    private static bool InSweep(DrawCommand c, float angle)
    {
        if (c.Kind != Shape.Arc || MathF.Abs(c.Sweep) >= 360) return true;
        float delta = (angle / Rad - c.Start % 360) * MathF.Sign(c.Sweep);
        return c.Sweep != 0 && (delta % 360 + 360) % 360 <= MathF.Abs(c.Sweep);
    }

    /// <summary>Degenerate inputs are valid commands but produce no ink on any backend.</summary>
    public static bool IsEmpty(this DrawCommand c)
    {
        if (c.Kind == Shape.Polygon)
            return !HasOddArea(c.Points.ToArray().Select(p => p.ToVector2()).ToArray());
        if (c.Kind == Shape.Lines)
        {
            var points = c.Points.Span;
            for (int i = 1; i < points.Length; ++i)
                if (points[i] != points[0]) return false;
            return true;
        }
        return c.Box.Width == 0 || c.Box.Height == 0 || c.Kind == Shape.Arc && c.Sweep == 0 ||
            c.Kind == Shape.Sprite && (c.Source.Width == 0 || c.Source.Height == 0);
    }

    public static bool Covers(this DrawCommand command, Vector2 screen)
    {
        var size = command.Viewport;
        if (!size.IsEmpty && (screen.X < 0 || screen.Y < 0 || screen.X >= size.Width || screen.Y >= size.Height))
            return false;
        if (command.IsEmpty() || !Matrix3x2.Invert(command.World, out var inverse)) return false;
        for (var layer = command.Layer; layer != null; layer = layer.Parent)
            if (layer.Clip is { } box)
            {
                if (!Matrix3x2.Invert(layer.World, out var clipInverse)) return false;
                var p = Vector2.Transform(screen, clipInverse);
                if (!box.Contains(p.X, p.Y)) return false;
            }
        // A boundary point alone is not a hit if the viewport or clips leave no drawable area.
        return Intersects(command, [Vector2.Transform(screen, inverse)]) &&
            (size.IsEmpty || command.Visible(size.Width, size.Height));
    }

    public static bool Visible(this DrawCommand command, int width, int height)
    {
        if (command.IsEmpty() || !Matrix3x2.Invert(command.World, out var inverse)) return false;
        // Express each clip directly in command space. A shared rotation must not
        // create a sliver of overlap by transforming a touching edge out and back.
        var region = Map(Corners(new(0, 0, width, height)), inverse);
        var toLayer = Matrix3x2.Identity;
        for (var layer = command.Layer; layer != null; layer = layer.Parent)
        {
            if (layer.Clip is { } box)
            {
                if (!Matrix3x2.Invert(toLayer, out var toLocal)) return false;
                region = IntersectConvex(Map(Corners(box), toLocal), region);
                if (region.Length < 3) return false;
            }
            toLayer *= layer.Local;
        }
        return Intersects(command, region);
    }

    // Work in local space, with either a single query point or the clipped viewport.
    private static bool Intersects(DrawCommand c, Vector2[] region)
    {
        if (c.Kind == Shape.Polygon)
        {
            var points = c.Points.ToArray().Select(p => p.ToVector2()).ToArray();
            return region.Length == 1 ? Inside(points, region[0]) :
                HasOddArea(points, region);
        }
        if (c.Kind == Shape.Lines)
        {
            var points = c.Points.Span;
            float distance = 0;
            for (int i = 1; i < points.Length; ++i)
            {
                Vector2 a = points[i - 1].ToVector2(), b = points[i].ToVector2();
                if (Segment(c, region, a, b, distance)) return true;
                distance += Vector2.Distance(a, b);
            }
            return false;
        }
        if (c.Kind is Shape.Ellipse or Shape.Arc or Shape.RadialGradient) return Oval(c, region);

        var outer = c.Box;
        outer.Inflate(c.Stroke / 2, c.Stroke / 2);
        if (outer.Width <= 0 || outer.Height <= 0) return false;
        if (region.Length == 1)
        {
            if (!outer.Contains(region[0].X, region[0].Y)) return false;
        }
        else
        {
            region = IntersectConvex(region, Corners(outer));
            if (region.Length < 3) return false;
        }
        if (c.Stroke == 0) return true;
        var inner = c.Box;
        inner.Inflate(-c.Stroke / 2, -c.Stroke / 2);
        if (region.Length == 1) return !inner.Contains(region[0].X, region[0].Y);
        // A point uses half-open edges, but a clipped area must extend past the rim.
        return region.Any(p => p.X < inner.Left || p.X > inner.Right || p.Y < inner.Top || p.Y > inner.Bottom);
    }

    private static bool Segment(DrawCommand c, Vector2[] region, Vector2 a, Vector2 b, float distance)
    {
        float length = Vector2.Distance(a, b);
        if (length == 0) return false;
        var along = (b - a) / length;
        var normal = new Vector2(-along.Y, along.X);
        float half = c.Stroke / 2;
        if (region.Length == 1)
        {
            var point = region[0] - a;
            float t = Vector2.Dot(point, along);
            return t >= 0 && t <= length && MathF.Abs(Vector2.Dot(point, normal)) <= half &&
                Ink(c, distance + t, 0);
        }
        var n = normal * half;
        var overlap = IntersectConvex(region, [a - n, b - n, b + n, a + n]);
        if (overlap.Length < 3) return false;
        float first = overlap.Min(p => Vector2.Dot(p - a, along));
        return Ink(c, distance + first, overlap.Max(p => Vector2.Dot(p - a, along)) - first);
    }

    // Dash lengths are in pen widths. Odd patterns reverse ink/gap on alternate repetitions.
    private static bool Ink(DrawCommand c, float distance, float span)
    {
        var pattern = c.Dashes.Span;
        if (pattern.IsEmpty) return true;
        float period = 0;
        foreach (float part in pattern) period += part;
        int n = pattern.Length % 2 == 0 ? pattern.Length : pattern.Length * 2;
        if (n != pattern.Length) period *= 2;
        float offset = MathF.Max(0, distance) / c.Stroke % period;
        for (int i = 0; i < n; ++i)
        {
            offset -= pattern[i % pattern.Length];
            if (offset < 0) return i % 2 == 0 || span / c.Stroke > -offset;
        }
        return true;
    }

    private static bool Oval(DrawCommand c, Vector2[] region)
    {
        var radii = new Vector2(c.Box.Width, c.Box.Height) * .5f;
        if (radii.X == 0 || radii.Y == 0) return false;
        var center = new Vector2(c.Box.X, c.Box.Y) + radii;
        var half = new Vector2(c.Stroke / 2);
        var outer = radii + half;
        var inner = radii - half;
        bool point = region.Length == 1;
        bool hollow = c.Stroke > 0 && inner.X > 0 && inner.Y > 0;
        bool InHole(Vector2 p)
        {
            double side = EllipseSide(p, center, inner);
            return point ? side < 0 : side <= 0;
        }
        if (!point && hollow && region.All(InHole)) return false;
        bool fullOval = c.Kind != Shape.Arc && c.Dashes.IsEmpty;
        foreach (var p in region)
        {
            double side = EllipseSide(p, center, outer);
            if (point ? side > 0 : side >= 0) continue;
            // A convex region reaching inside the outer ellipse and outside the
            // hole must cross the stroke, even if no vertex lies on the stroke.
            if (!point && fullOval) return true;
            if (hollow && InHole(p)) continue;
            var delta = p - center;
            float angle = MathF.Atan2(delta.Y / radii.Y, delta.X / radii.X);
            if (InSweep(c, angle) && (c.Dashes.IsEmpty || Ink(c, ArcLength(radii, angle), 0))) return true;
        }
        if (point) return false;
        if (fullOval) return Inside(region, center) || EdgeCrossesEllipse(region, center, outer);
        return StrokeOverlaps(c, region, center, radii, inner, outer);
    }

    // Scale to a circle without dividing the coordinates. Test vertices directly:
    // reconstructing an endpoint as a + (b - a) can move a tangent inside.
    private static double EllipseSide(Vector2 p, Vector2 center, Vector2 radii)
    {
        double x = ((double)p.X - center.X) * radii.Y, y = ((double)p.Y - center.Y) * radii.X;
        double radius = (double)radii.X * radii.Y;
        return x * x + y * y - radius * radius;
    }

    private static bool EdgeCrossesEllipse(Vector2[] region, Vector2 center, Vector2 radii)
    {
        double radius = (double)radii.X * radii.Y;
        double radius2 = radius * radius;
        var a = region[^1];
        foreach (var b in region)
        {
            double x = ((double)a.X - center.X) * radii.Y, y = ((double)a.Y - center.Y) * radii.X;
            // Only a projection strictly between the endpoints can be closer.
            double dx = ((double)b.X - a.X) * radii.Y, dy = ((double)b.Y - a.Y) * radii.X;
            double length2 = dx * dx + dy * dy;
            double projection = -(x * dx + y * dy);
            double cross = x * dy - y * dx;
            if (projection > 0 && projection < length2 && cross * cross < radius2 * length2) return true;
            a = b;
        }
        return false;
    }

    // The radial overlap between a convex clip and an elliptical ring can change
    // only at a clip vertex or an intersection of a clip edge with either ellipse.
    // Split there and at the sweep boundaries. No angular tessellation is needed,
    // even for subpixel clips on very large arcs.
    private static bool StrokeOverlaps(DrawCommand c, Vector2[] region, Vector2 center, Vector2 radii,
        Vector2 inner, Vector2 outer)
    {
        bool hole = inner.X > 0 && inner.Y > 0;
        List<double> angles = [0, Math.Tau];
        void AddAngle(double angle) => angles.Add((angle % Math.Tau + Math.Tau) % Math.Tau);
        void Vertex(double x, double y) => AddAngle(Math.Atan2(y / radii.Y, x / radii.X));
        if (c.Kind == Shape.Arc)
        {
            AddAngle(c.Start % 360 * (Math.PI / 180));
            AddAngle((c.Start % 360 + c.Sweep % 360) * (Math.PI / 180));
        }

        Vector2 a = region[^1] - center;
        foreach (var point in region)
        {
            var b = point - center;
            Vertex(b.X, b.Y);
            void AddIntersections(Vector2 r)
            {
                double x = (double)a.X / r.X, y = (double)a.Y / r.Y;
                double dx = ((double)b.X - a.X) / r.X, dy = ((double)b.Y - a.Y) / r.Y;
                double length2 = dx * dx + dy * dy;
                double dot = x * dx + y * dy;
                double discriminant = dot * dot - length2 * (x * x + y * y - 1);
                if (length2 == 0 || discriminant < 0) return;
                void Root(double t)
                {
                    if (t > 0 && t < 1) Vertex((x + t * dx) * r.X, (y + t * dy) * r.Y);
                }
                Root((-dot - Math.Sqrt(discriminant)) / length2);
                Root((-dot + Math.Sqrt(discriminant)) / length2);
            }
            AddIntersections(outer);
            if (hole) AddIntersections(inner);
            a = b;
        }

        angles.Sort();
        for (int i = 1; i < angles.Count; ++i)
        {
            double lo = angles[i - 1], hi = angles[i];
            if (hi <= lo) continue;
            double angle = (lo + hi) / 2;
            if (!InSweep(c, (float)angle)) continue;
            double dx = radii.X * Math.Cos(angle), dy = radii.Y * Math.Sin(angle);
            double Radius(Vector2 r) => 1 / Math.Sqrt(dx * dx / r.X / r.X + dy * dy / r.Y / r.Y);
            double start = hole ? Radius(inner) : 0, end = Radius(outer);
            double first = double.PositiveInfinity, last = double.NegativeInfinity;
            a = region[^1] - center;
            foreach (var point in region)
            {
                var b = point - center;
                double sideA = dx * a.Y - dy * a.X, sideB = dx * b.Y - dy * b.X;
                if ((sideA > 0) != (sideB > 0))
                {
                    double distance = ((double)a.X * b.Y - (double)b.X * a.Y) / (sideB - sideA);
                    first = Math.Min(first, distance);
                    last = Math.Max(last, distance);
                }
                a = b;
            }
            if (first >= end || last <= start) continue;
            if (c.Dashes.IsEmpty) return true;
            float offset = ArcLength(radii, (float)lo);
            if (Ink(c, offset, ArcLength(radii, (float)hi) - offset)) return true;
        }
        return false;
    }

    private static float ArcLength(Vector2 radii, float angle)
    {
        if (angle < 0) angle += MathF.Tau;
        if (radii.X == radii.Y) return radii.X * angle;
        int steps = (int)MathF.Ceiling(angle / Rad);
        float length = 0;
        var previous = new Vector2(radii.X, 0);
        for (int i = 1; i <= steps; ++i)
        {
            float t = i * angle / steps;
            var next = radii * new Vector2(MathF.Cos(t), MathF.Sin(t));
            length += Vector2.Distance(previous, next);
            previous = next;
        }
        return length;
    }

    private static double Cross(Vector2 origin, Vector2 a, Vector2 b) =>
        ((double)a.X - origin.X) * ((double)b.Y - origin.Y) -
        ((double)a.Y - origin.Y) * ((double)b.X - origin.X);

    // Within each band between vertex and crossing heights, the horizontal order
    // of all edges is fixed. Pairing the intersections implements the same even-odd
    // rule as picking, without cancellation of opposite lobes or rounded clip edges.
    private static bool HasOddArea(Vector2[] polygon, Vector2[]? region = null)
    {
        var levels = new SortedSet<double>();
        List<(Vector2 A, Vector2 B)> edges = [];
        void AddEdges(Vector2[] path)
        {
            var a = path[^1];
            foreach (var b in path)
            {
                levels.Add(b.Y);
                if (a.Y != b.Y) edges.Add(a.Y < b.Y ? (a, b) : (b, a));
                a = b;
            }
        }
        AddEdges(polygon);
        int shapeEdges = edges.Count;
        if (region != null) AddEdges(region);

        static double Slope(Vector2 a, Vector2 b) => ((double)b.X - a.X) / ((double)b.Y - a.Y);
        for (int i = 0; i < shapeEdges; ++i)
        {
            var (a, b) = edges[i];
            for (int j = i + 1; j < edges.Count; ++j)
            {
                var (c, d) = edges[j];
                double lo = Math.Max(a.Y, c.Y), hi = Math.Min(b.Y, d.Y);
                if (lo >= hi) continue;
                double first = Slope(a, b), second = Slope(c, d);
                if (first == second) continue;
                double y = (c.X - (double)a.X + first * a.Y - second * c.Y) / (first - second);
                if (y > lo && y < hi) levels.Add(y);
            }
        }

        List<double> hits = [];
        double previous = levels.Min;
        foreach (double level in levels)
        {
            if (level == previous) continue;
            double y = (previous + level) / 2;
            previous = level;
            hits.Clear();
            double left = double.PositiveInfinity, right = double.NegativeInfinity;
            for (int i = 0; i < edges.Count; ++i)
            {
                var (a, b) = edges[i];
                if (y < a.Y || y >= b.Y) continue;
                double x = a.X + (y - a.Y) * Slope(a, b);
                if (i < shapeEdges) hits.Add(x);
                else
                {
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                }
            }
            hits.Sort();
            for (int i = 1; i < hits.Count; i += 2)
                if (hits[i - 1] < hits[i] && (region == null || hits[i - 1] < right && hits[i] > left))
                    return true;
        }
        return false;
    }

    private static bool Inside(Vector2[] polygon, Vector2 p)
    {
        bool inside = false;
        var a = polygon[^1];
        foreach (var b in polygon)
        {
            // A half-open ray counts a shared vertex once. Normalize the direction
            // so adjacent polygons evaluate the same edge with identical arithmetic.
            var (lo, hi) = a.Y < b.Y ? (a, b) : (b, a);
            if (lo.Y <= p.Y && p.Y < hi.Y &&
                p.X < lo.X + ((double)hi.X - lo.X) * (p.Y - (double)lo.Y) / (hi.Y - (double)lo.Y))
                inside = !inside;
            a = b;
        }
        return inside;
    }

    // Sutherland-Hodgman clipping, also valid for mirrored (opposite winding) clips.
    private static Vector2[] IntersectConvex(Vector2[] polygon, Vector2[] clip)
    {
        int winding = Math.Sign(Area(clip));
        if (winding == 0) return [];
        var a = clip[^1];
        foreach (var b in clip)
        {
            if (polygon.Length < 3) return [];
            List<Vector2> result = [];
            var previous = polygon[^1];
            double from = Cross(a, b, previous) * winding;
            foreach (var point in polygon)
            {
                double to = Cross(a, b, point) * winding;
                // Boundary vertices are already kept below. Interpolate only strict
                // crossings and preserve the exact coordinate of axis-aligned edges.
                if (from * to < 0)
                {
                    double t = from / (from - to);
                    result.Add(new(
                        a.X == b.X ? a.X : (float)(previous.X + ((double)point.X - previous.X) * t),
                        a.Y == b.Y ? a.Y : (float)(previous.Y + ((double)point.Y - previous.Y) * t)));
                }
                if (to >= 0) result.Add(point);
                previous = point;
                from = to;
            }
            polygon = result.ToArray();
            a = b;
        }
        return Area(polygon) == 0 ? [] : polygon;
    }

    private static double Area(Vector2[] p)
    {
        double area = 0;
        for (int i = 2; i < p.Length; ++i) area += Cross(p[0], p[i - 1], p[i]);
        return area;
    }
}
