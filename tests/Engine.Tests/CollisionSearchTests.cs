using System.Diagnostics;
using System.Numerics;
using Engine.Core;
using Engine.TwoD;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class CollisionSearchTests(ITestOutputHelper log)
{
    // Exhaustive reference: minimize convex signed separation along each segment,
    // then bisect the first crossing. No grid, slab or corner intersection code.
    readonly record struct Shape(Vector2 P, Vector2 Half, float R)
    {
        public CollisionBody2D Body(string layer) =>
            R > 0 ? new(P, layer, radius: R) : new(P, layer, size: 2 * Half);
        public double Gap(Shape other, Vector2 delta = default, double t = 0)
        {
            double x = Math.Abs((double)P.X - other.P.X + t * delta.X) - Half.X - other.Half.X;
            double y = Math.Abs((double)P.Y - other.P.Y + t * delta.Y) - Half.Y - other.Half.Y;
            if (x <= 0 || y <= 0) return Math.Max(x, y) - R - other.R;
            return Math.Sqrt(x * x + y * y) - R - other.R;
        }
        public bool Approaches(Shape other, Vector2 axis)
        {
            // A contact blocks only motion into the obstacle.
            if (Vector2.Dot(other.P - P, axis) <= 0) return false;
            bool x = axis.X != 0;
            // Crossing a core's face requires starting outside the face on that
            // axis. Small rounding errors on the other axis must not block sliding.
            var offset = Vector2.Abs(other.P - P);
            if (x ? offset.X < Half.X + other.Half.X : offset.Y < Half.Y + other.Half.Y) return false;
            float size = x ? Half.Y : Half.X, extent = x ? other.Half.Y : other.Half.X;
            if (R + other.R > 0) return Math.Abs(x ? (double)P.Y - other.P.Y : (double)P.X - other.P.X)
                < (double)size + extent + R + other.R;
            float a = (x ? P.Y : P.X) - size, b = (x ? other.P.Y : other.P.X) - extent;
            return a < b + 2 * extent && b < a + 2 * size;
        }

        public double? Cast(Shape other, Vector2 delta)
        {
            if (Gap(other) < 0) return 0;
            double a = 0, b = 1;
            for (int i = 0; i < 52; i++)
            {
                double l = (2 * a + b) / 3, r = (a + 2 * b) / 3;
                if (Gap(other, delta, l) < Gap(other, delta, r)) b = r;
                else a = l;
            }
            if (Gap(other, delta, b) > 1e-9) return null;
            a = 0;
            for (int i = 0; i < 45; i++)
            {
                double t = (a + b) / 2;
                if (Gap(other, delta, t) <= 0) b = t;
                else a = t;
            }
            return b;
        }
    }

    [Fact]
    public void GridAndSweepsAgreeWithAllPairs()
    {
        Random rng = new(473);
        float F(float radius) => rng.NextSingle() * radius;
        Vector2 Point() => new(F(160) - 80, F(160) - 80);
        Shape RandomShape(int i) => i % 2 == 0
            ? new(Point(), new(1 + F(9), 1 + F(9)), 0) : new(Point(), default, 1 + F(9));
        for (int scene = 0; scene < 30; scene++)
        {
            var world = new World();
            var space = CollisionTests.Space(world);
            Shape[] walls = Enumerable.Range(0, 48).Select(RandomShape)
                .Append(new Shape(new(-100, 90), new(100000, 4), 0)).ToArray();
            for (int i = 0; i < walls.Length; i++)
                world.Spawn($"w{i}").Add(walls[i].Body("player"));
            var expected = new List<(string, string)>();
            for (int i = 0; i < walls.Length; i++)
                for (int j = i + 1; j < walls.Length; j++)
                    if (walls[i].Gap(walls[j]) <= 0) expected.Add(($"w{i}", $"w{j}"));
            // Change the layer rules for the contact-only world so every pair is eligible.
            var contacts = new World();
            var tracker = CollisionSpace2D.Create(contacts, new CollisionLayer2D("all", [], ["all"]));
            for (int i = 0; i < walls.Length; i++) contacts.Spawn($"w{i}").Add(walls[i].Body("all"));
            tracker.StepContacts(1);
            Assert.Equal(expected, tracker.Events.ToArray().Select(e => (e.A.Entity!, e.B.Entity!)));
            var buffer = new CollisionTarget2D[walls.Length];
            for (int n = 0; n < 12; n++)
            {
                Shape shape = RandomShape(n);
                var d = Point() * 3;
                int count = shape.R == 0 ? space.OverlapBox(shape.P, 2 * shape.Half, buffer) :
                    space.OverlapCircle(shape.P, shape.R, buffer);
                var overlaps = walls.Select((w, i) => (w, i)).Where(x => shape.Gap(x.w) < 0).Select(x => $"w{x.i}").ToArray();
                Assert.Equal(overlaps, buffer.Take(count).Select(t => t.Entity));
                var cast = shape.R == 0 ? space.CastBox(shape.P, 2 * shape.Half, d) : space.CastCircle(shape.P, shape.R, d);
                CheckCast(shape, cast);
                CheckCast(new(shape.P, default, 0), space.Raycast(shape.P, d));
                void CheckCast(Shape movingShape, CollisionHit2D? actual)
                {
                    var best = walls.Select((w, i) => (i, t: movingShape.Cast(w, d)))
                        .Where(x => x.t != null).OrderBy(x => x.t).FirstOrDefault();
                    Assert.Equal(best.t == null ? null : $"w{best.i}", actual?.Target.Entity);
                    if (actual is not { } hit) return;
                    Assert.InRange(Math.Abs(best.t!.Value - hit.Fraction), 0, .00001);
                    if (hit.Fraction == 0) return;
                    var point = new Shape(hit.Point, default, 0);
                    Assert.InRange(Math.Abs(point.Gap(walls[best.i])), 0, .0001);
                    Assert.InRange(Math.Abs(point.Gap(movingShape with { P = movingShape.P + hit.Fraction * d })), 0, .0001);
                    Assert.InRange(hit.Normal.Length(), .9999f, 1.0001f);
                    Assert.True(Vector2.Dot(hit.Normal, d) <= 0);
                }
                var actor = shape.Body("player");
                world.Spawn("actor").Add(actor);
                actor.Velocity = d;
                var move = space.Move("actor", 1);
                Assert.Equal(overlaps.Length > 0, move.StartedOverlapping);
                var current = shape;
                foreach (bool x in new[] { true, false })
                {
                    Vector2 axis = x ? new(d.X, 0) : new(0, d.Y);
                    var best = walls.Select((w, i) => (w, i)).Where(v => shape.Gap(v.w) >= 0 &&
                            current.Approaches(v.w, axis))
                        .Select(v => (v.i, t: current.Cast(v.w, axis)))
                        .Where(v => v.t != null).OrderBy(v => v.t).FirstOrDefault();
                    var actualWall = (x ? move.Horizontal : move.Vertical)?.Entity;
                    var expectedWall = best.t == null ? null : $"w{best.i}";
                    if (actualWall != expectedWall)
                        log.WriteLine($"scene {scene} n {n} {axis} {shape} {current} {d} {best} {walls[best.i]} {current.Gap(walls[best.i])} {move} {actor.Center}");
                    Assert.Equal(expectedWall, actualWall);
                    var p = current.P + axis * (float)(best.t ?? 1);
                    Assert.InRange(Math.Abs(x ? p.X - actor.Center.X : p.Y - actor.Center.Y), 0, .0001f);
                    // The X boundary is rounded to float before the Y sweep.
                    current = current with { P = new(actor.Center.X, p.Y) };
                }
                world.Remove("actor");
            }
        }
    }

    [Fact]
    public void LongSweepsAgreeWithEveryWall()
    {
        Random rng = new(1207);
        Vector2 Point() => new(rng.NextSingle() * 1000 - 500, rng.NextSingle() * 1000 - 500);
        World world = new();
        var space = CollisionTests.Space(world);
        Shape[] walls = Enumerable.Range(0, 1200).Select(i => i % 2 == 0
            ? new Shape(Point(), new(4, 6), 0) : new Shape(Point(), default, 5)).ToArray();
        for (int i = 0; i < walls.Length; i++) world.Spawn($"w{i}").Add(walls[i].Body("wall"));

        for (int i = 0; i < 48; i++)
        {
            Vector2 from = Point();
            Vector2 d = (i % 4) switch
            {
                0 => new(1500, 0), 1 => new(0, -1500), _ => Point() * 3
            };
            Shape shape = (i % 3) switch
            {
                0 => new(from, default, 0), 1 => new(from, new(11, 4), 0), _ => new(from, default, 9)
            };
            var best = walls.Select((w, j) => (j, t: shape.Cast(w, d)))
                .Where(x => x.t != null).OrderBy(x => x.t).FirstOrDefault();
            var hit = (i % 3) switch
            {
                0 => space.Raycast(from, d), 1 => space.CastBox(from, 2 * shape.Half, d),
                _ => space.CastCircle(from, shape.R, d)
            };
            Assert.Equal(best.t == null ? null : $"w{best.j}", hit?.Target.Entity);
            if (hit != null) Assert.InRange(Math.Abs(best.t!.Value - hit.Value.Fraction), 0, .00001);
        }
    }

    [Fact]
    public void SweepsSkipDistantCellsEvenInsideTheBoundingBox()
    {
        World world = new();
        var space = CollisionTests.Space(world);
        for (int i = 0; i < 1200; i++)
            world.Spawn($"w{i}").Add(new CollisionBody2D(new(600 + i % 30 * 8, 50 + i / 30 * 8),
                "wall", size: new(8)));
        world.Spawn("a").Add(new CollisionBody2D(default, "player", radius: 2) { Velocity = new(3000, 0) });
        foreach (Vector2 d in new Vector2[] { new(900, 700), new(0, 3000), new(3000, 0) })
        {
            Assert.Null(space.Raycast(default, d, "wall"));
            Assert.Null(space.CastCircle(default, 3, d, "wall"));
            Assert.Null(space.CastBox(default, new(6), d, "wall"));
        }
        Assert.Null(space.Move("a", 1).Horizontal);
        Assert.Equal(0, space.NarrowPhaseTests);
    }

    [Fact]
    public void PathEdgesCheckTheWholeStaircaseRectangle()
    {
        World world = new();
        var space = CollisionTests.Space(world);
        world.Spawn("a").Add(new CollisionBody2D(new(32), "player", size: new(8)));
        // Well away from the diagonal, but on the horizontal-first route.
        world.Spawn("corner").Add(new CollisionBody2D(new(92, 32), "wall", size: new(4)));
        for (int i = 0; i < 1500; i++)
            world.Spawn($"w{i}").Add(new CollisionBody2D(new(10000 + 8 * i, 10000), "wall", size: new(4)));
        PathWalk2D walk = default;
        var path = new Pathfinder2D(2, 2, 64).Find(space, "a", new(96), ref walk);
        Assert.True(path.Found);
        Assert.Equal(20, path.Cost);
        Assert.Equal(new Vector2(32, 96), walk.Remaining[0]);
    }

    [Fact]
    public void ADispersedCrowdLeavesOnlyLiveCellsToScan()
    {
        World world = new();
        var space = CollisionTests.Space(world);
        for (int i = 0; i < 10000; i++)
            world.Spawn($"b{i}").Add(new CollisionBody2D(new(i % 100 * 16, i / 100 * 16), "wall", radius: 4));
        Assert.Equal(10000, space.OverlapBox(new(800), new(1700), []));
        // Leave holes throughout the index, including near its beginning.
        for (int i = 9999; i >= 0; i--)
            if (i % 500 != 0) world.Remove($"b{i}");
        var hits = new CollisionTarget2D[20];
        Assert.Equal(20, space.OverlapBox(new(800), new(1700), hits));
        for (int i = 0; i < 20; i++)
        {
            string id = $"b{i * 500}";
            Assert.Equal(id, hits[i].Entity);
            Assert.Equal(id, space.Raycast(new(-12, 80 * i - 6), new(60, 30)).GetValueOrDefault().Target.Entity);
        }

        // NarrowPhaseTests cannot see empty slots traversed by a dictionary
        // enumerator. Inspect the scan range without exposing grid internals
        // as a game API or depending on wall time in CI.
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance |
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        static object Field(object obj, string name) => obj.GetType().GetField(name, flags)!.GetValue(obj)!;
        var levels = (System.Collections.IDictionary)Field(Field(space, "grid"), "levels");
        object level = Assert.Single(levels.Values.Cast<object>());
        var cells = Assert.IsAssignableFrom<System.Collections.IList>(Field(level, "Cells"));
        Assert.Equal(20, cells.Count);
    }

    [Fact]
    public void RepeatedlyFillingAndVacatingCellsReusesStorage()
    {
        AllocationCheck.Zero(Measure, log.WriteLine);

        static long Measure()
        {
            World world = new();
            var space = CollisionTests.Space(world);
            var ids = Enumerable.Range(0, 256).Select(i => $"b{i}").ToArray();
            for (int i = 0; i < ids.Length; i++)
                world.Spawn(ids[i]).Add(new CollisionBody2D(new(i * 16, 0), "wall", radius: 4));

            void Cycle()
            {
                for (int i = 20; i < ids.Length; i++) space.Teleport(ids[i], new(i % 20 * 16, 0));
                space.Raycast(new(-10, 0), new(60, 30));
                for (int i = 20; i < ids.Length; i++) space.Teleport(ids[i], new(i * 16, 0));
                space.Raycast(new(-10, 0), new(5000, 0));
            }

            for (int i = 0; i < 4; i++) Cycle();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 32; i++) Cycle();
            return GC.GetAllocatedBytesForCurrentThread() - start;
        }
    }

    [Fact]
    public void StableQueriesAllocateNothingAndDoublingAreaScales()
    {
        long Measure(int rows)
        {
            long pairs = 0;
            AllocationCheck.Zero(() => QueryBytes(rows, out pairs), log.WriteLine, $"({rows * 50} bodies)");
            return pairs;
        }

        long QueryBytes(int rows, out long pairs)
        {
            World world = new();
            var space = CollisionTests.Space(world);
            var movers = new List<string>();
            for (int i = 0; i < rows * 50; i++)
            {
                var id = $"e{i}";
                bool moving = i % 5 == 0;
                var p = new Vector2(i % 50 * 16 - 400, i / 50 * 20 - 400);
                world.Spawn(id).Add(new CollisionBody2D(p, moving ? "player" : "wall", size: new(16)));
                if (moving) movers.Add(id);
            }
            void Tick(int tick)
            {
                foreach (string id in movers)
                {
                    world.Find(id).Get<CollisionBody2D>().Velocity = new(0, tick % 2 == 0 ? -1 : 1);
                    space.Move(id, .1f);
                }
                space.StepContacts(tick);
            }
            for (int i = 0; i < 8; i++) Tick(i);
            long before = space.NarrowPhaseTests, allocated = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            for (int i = 8; i < 28; i++) Tick(i);
            var elapsed = Stopwatch.GetElapsedTime(start);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            pairs = (space.NarrowPhaseTests - before) / 20;
            log.WriteLine($"{rows * 50} bodies, {movers.Count} movers: {elapsed.TotalMilliseconds / 20:F4} ms/tick, {bytes / 20.0:F1} B/tick, {pairs} narrow tests/tick");
            Assert.InRange(pairs, 1, rows * 50 * 100L);
            var buffer = new CollisionTarget2D[16];
            void Query()
            {
                space.OverlapBox(default, new(16), buffer, "wall");
                space.OverlapBox(default, new(200), buffer, "wall");
                space.OverlapCircle(default, 16, buffer, "player", "e0");
                space.Raycast(default, new(70, 10), "wall");
                space.CastCircle(default, 3, new(-80, -20), "wall");
                space.CastBox(default, new(30), new(-60, 10), "player");
            }
            for (int i = 0; i < 20; i++) Query();
            allocated = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) Query();
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        long small = Measure(50), large = Measure(100);
        Assert.True(large <= small * 2.5, $"{small} => {large}");
    }
}
