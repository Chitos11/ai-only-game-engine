using System.Numerics;
using Engine.Core;
using Engine.ThreeD;
using static Engine.Tests.CollisionScene3DTests;

namespace Engine.Tests;

public sealed class CollisionReference3DTests
{
    // Signed gap to the Minkowski sum. The reference searches for the minimum
    // and bisects first entry, independently of the engine's analytic sweep.
    private readonly record struct Shape(Vector3 Center, Vector3 Half, float Radius)
    {
        public double Gap(Shape wall, Vector3 delta = default, double t = 0)
        {
            var center = Center;
            var half = Half;
            double Axis(int i) => Math.Abs((double)center[i] - wall.Center[i] + t * delta[i]) - half[i] - wall.Half[i];
            double x = Axis(0), y = Axis(1), z = Axis(2);
            double r = (double)Radius + wall.Radius;
            if (r == 0) return Math.Max(x, Math.Max(y, z));
            x = Math.Max(x, 0); y = Math.Max(y, 0); z = Math.Max(z, 0);
            return x * x + y * y + z * z - r * r;
        }

        public double Entry(Shape wall, Vector3 delta)
        {
            if (Gap(wall) < 0) return 0;
            if (delta == default) return double.PositiveInfinity;
            double a = 0, b = 1.000001;
            for (int i = 0; i < 60; i++)
            {
                double u = (2 * a + b) / 3, v = (a + 2 * b) / 3;
                if (Gap(wall, delta, u) <= Gap(wall, delta, v)) b = v;
                else a = u;
            }
            if (Gap(wall, delta, b) >= 0) return double.PositiveInfinity;
            a = 0;
            for (int i = 0; i < 60; i++)
            {
                double m = (a + b) / 2;
                if (Gap(wall, delta, m) < 0) b = m;
                else a = m;
            }
            return a <= 1 ? a : double.PositiveInfinity;
        }

        public CollisionBody3D Body(string layer) => Radius == 0
            ? new(Center, layer, Half * 2) : new(Center, layer, radius: Radius);
    }

    [Fact]
    public void CompareAllShapesWithoutAnIndex()
    {
        var random = new Random(71645);
        float F() => random.NextSingle() * 16 - 8;
        Vector3 Point() => new(F(), F(), F());
        float Radius() => random.NextSingle() * 2 + .25f;
        Shape Next(int index) => index % 2 == 0
            ? new(Point(), new(Radius(), Radius(), Radius()), 0) : new(Point(), default, Radius());

        for (int scene = 0; scene < 120; scene++)
        {
            var w = new World();
            var space = CollisionSpace3D.Create(w, new CollisionLayer3D("all", ["all"], ["all"]));
            var items = Enumerable.Range(0, 22).Select(Next).ToArray();
            var ids = Enumerable.Range(0, items.Length).Select(i => $"body{i}").ToArray();
            var hits = new CollisionTarget3D[items.Length];
            for (int i = 0; i < items.Length; i++) w.Spawn(ids[i]).Add(items[i].Body("all"));
            space.StepContacts(0);
            var pairs = from i in Enumerable.Range(0, items.Length)
                        from j in Enumerable.Range(i + 1, items.Length - i - 1)
                        where items[i].Gap(items[j]) <= 0
                        select (ids[i], ids[j]);
            Assert.Equal(pairs, space.Events.ToArray().Select(e => (e.A.Entity!, e.B.Entity!)));

            for (int q = 0; q < 9; q++)
            {
                int kind = q % 3;
                var shape = kind == 2 ? new Shape(Point(), default, 0) : Next(kind);
                Vector3 delta = Point() * 2;
                if (kind != 2)
                {
                    int count = kind == 0 ? space.OverlapBox(shape.Center, shape.Half * 2, hits)
                        : space.OverlapSphere(shape.Center, shape.Radius, hits);
                    Assert.Equal(ids.Where((_, i) => shape.Gap(items[i]) < 0), hits.Take(count).Select(x => x.Entity));
                }
                var hit = kind switch
                {
                    0 => space.CastBox(shape.Center, shape.Half * 2, delta),
                    1 => space.CastSphere(shape.Center, shape.Radius, delta),
                    _ => space.Raycast(shape.Center, delta)
                };
                var closest = items.Select((other, i) => (Id: ids[i], Time: shape.Entry(other, delta)))
                    .Where(x => double.IsFinite(x.Time)).OrderBy(x => x.Time).FirstOrDefault();
                Assert.Equal(closest.Id, hit?.Target.Entity);
                if (hit is { } actual)
                    Assert.InRange(Math.Abs(closest.Time - actual.Fraction), 0, .00001);
            }

            for (int i = 0; i < 2; ++i)
            {
                var start = items[i];
                var shape = start;
                var body = w.Find(ids[i]).Get<CollisionBody3D>();
                var velocity = body.Velocity = Point() * 3;
                var result = space.Move(ids[i], 1);
                Assert.Equal(items.Where((_, j) => j != i).Any(x => start.Gap(x) < 0), result.StartedOverlapping);
                for (int axis = 0; axis < 3; axis++)
                {
                    Vector3 delta = default;
                    delta[axis] = velocity[axis];
                    string? expected = null;
                    double best = double.PositiveInfinity;
                    for (int j = 0; j < items.Length; j++)
                    {
                        if (i == j || start.Gap(items[j]) < 0) continue;
                        double t = shape.Entry(items[j], delta);
                        if (t >= best) continue;
                        expected = ids[j];
                        best = t;
                    }
                    var blocker = axis switch { 0 => result.Horizontal, 1 => result.Vertical, _ => result.Depth };
                    Assert.Equal(expected, blocker?.Entity);
                    double end = shape.Center[axis] + Math.Min(best, 1) * velocity[axis];
                    Assert.InRange(Math.Abs(body.Center[axis] - end), 0, .00001);
                    Assert.Equal(expected == null ? velocity[axis] : 0, body.Velocity[axis]);
                    var p = shape.Center;
                    p[axis] = body.Center[axis]; // Continue from the actual rounded stop.
                    shape = shape with { Center = p };
                }
                items[i] = shape;
            }
        }
    }
}
