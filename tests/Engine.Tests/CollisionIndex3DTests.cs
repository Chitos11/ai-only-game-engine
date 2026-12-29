using System.Diagnostics;
using System.Numerics;
using Engine.Core;
using Engine.ThreeD;
using Xunit.Abstractions;
using static Engine.Tests.CollisionScene3DTests;

namespace Engine.Tests;

public sealed class CollisionIndex3DTests(ITestOutputHelper log)
{
    private sealed class Field
    {
        private readonly World world = new();
        private readonly (string Id, CollisionBody3D Body)[] movers;
        public readonly CollisionSpace3D Index;
        private readonly CollisionTarget3D[] buffer = new CollisionTarget3D[8];
        private int tick;

        public Field(int count, float unit)
        {
            movers = new (string, CollisionBody3D)[count / 5];
            Index = Space(world);
            for (int i = 0; i < count; i++)
            {
                string id = $"unit{i}";
                var center = new Vector3(i % 25, 1.5f * (i / 25 % 10), 1.5f * (i / 250)) * unit;
                bool moving = i % 5 == 0;
                var body = moving ? new CollisionBody3D(center, "player", radius: unit / 2)
                    { Velocity = new(0, unit / 16, 0) } : new CollisionBody3D(center, "wall", new(unit));
                if (moving) movers[i / 5] = (id, body);
                world.Spawn(id).Add(body);
            }
        }

        public void Move()
        {
            foreach (var (id, body) in movers)
            {
                body.Velocity = -body.Velocity;
                Index.Move(id, 1);
            }
        }

        public void Query()
        {
            foreach (var (id, body) in movers)
            {
                Index.Raycast(body.Center, new(3), exclude: id);
                Index.CastBox(body.Center, new(.5f), new(-2), exclude: id);
                Index.CastSphere(body.Center, .25f, new(1), exclude: id);
                Index.OverlapBox(body.Center, Vector3.One, buffer);
                Index.OverlapSphere(body.Center, 1, buffer);
            }
        }

        public void Contacts() => Index.StepContacts(++tick);
        public void Step() { Move(); Contacts(); }

        public void Change()
        {
            long before = Index.GridInsertions;
            world.Spawn("new").Add(new CollisionBody3D(new(-50), "player", radius: 1));
            Assert.Equal(1, Index.OverlapSphere(new(-50), 1, buffer));
            world.Remove("new");
            Assert.Equal(0, Index.OverlapSphere(new(-50), 1, buffer));
            Assert.Equal(before + 1, Index.GridInsertions);
        }
    }

    [Fact]
    public void DensityAndUnitsBoundTheWork()
    {
        long min = long.MaxValue, max = 0;
        foreach (var unit in new[] { .25f, .375f, 1, 1.625f, 3.25f, 7.75f, 16, 32 })
        {
            long Work(int count)
            {
                var scene = new Field(count, unit);
                scene.Step();
                long tests = scene.Index.NarrowPhaseTests;
                Assert.Equal(count / 25 * 9, scene.Index.Events.Length);
                scene.Change();
                return tests;
            }
            long one = Work(2500), two = Work(5000);
            min = Math.Min(min, one);
            max = Math.Max(max, one);
            Assert.InRange(one, 900, 100000);
            Assert.InRange(two, one, one * 5 / 2);
            log.WriteLine($"unit {unit}: 2500 = {one}, 5000 = {two}");
        }
        Assert.True(max <= min * 3);
    }

    [Fact]
    public void MeasureShortWarmIntervals()
    {
        foreach (var part in new[] { "move", "query", "contacts" })
            AllocationCheck.Zero(() =>
            {
                var field = new Field(2500, 1);
                Action interval = part switch { "move" => field.Move, "query" => field.Query, _ => field.Contacts };
                for (int i = 0; i < 8; i++) { field.Step(); field.Query(); }
                long start = GC.GetAllocatedBytesForCurrentThread();
                interval();
                long used = GC.GetAllocatedBytesForCurrentThread() - start;
                log.WriteLine($"2500 {part} allocated {used} bytes");
                return used;
            }, log.WriteLine, part);
        var sample = new Field(2500, 1);
        for (int i = 0; i < 8; i++) sample.Step();
        long time = Stopwatch.GetTimestamp();
        for (int i = 0; i < 16; i++) sample.Step();
        log.WriteLine($"2000 static, 500 moving, move + contacts {Stopwatch.GetElapsedTime(time).TotalMilliseconds / 16:F3} ms/tick");
    }

    [Fact]
    public void LongDiagonalPrunesOffAxisObjectsEvenInsideTheRayBounds()
    {
        foreach (int count in new[] { 2500, 10000, 20000 })
        {
            var world = new World();
            var space = Space(world);
            var rng = new Random(357);
            var direction = Vector3.Normalize(new(3, 4, 5));
            for (int i = 0; i < count; i++)
            {
                var center = new Vector3(rng.Next(400), rng.Next(550), rng.Next(700));
                if (Vector3.Cross(center, direction).Length() < 3) center.X += 10;
                world.Spawn($"w{i}").Add(new CollisionBody3D(center, "wall", Vector3.One));
            }
            world.Spawn("goal").Add(new CollisionBody3D(direction * 996, "item", radius: .5f));
            Assert.Equal("goal", space.Raycast(default, direction * 1000)?.Target.Entity);
            log.WriteLine($"ray 1000, {count} walls: {space.NarrowPhaseTests} precise, {space.BoundsTests} bounds");
            Assert.InRange(space.NarrowPhaseTests, 1, 5);
            Assert.InRange(space.BoundsTests, 1, count / 2);
        }
    }

    [Fact]
    public void BoundaryRayKeepsTerrainAndSpawnTiesAfterUnrelatedInsertions()
    {
        var world = new World();
        var space = Space(world, true);
        Vector3 left = new(-.5f, .5f, .5f), right = new(.5f, -.5f, .5f);
        space.RegisterTiles("wall", [new(left, Vector3.One), new(right, Vector3.One)]);
        world.Spawn("z").Add(new CollisionBody3D(right, "item", Vector3.One));
        world.Spawn("a").Add(new CollisionBody3D(left, "item", Vector3.One));
        Vector3 origin = new(0, 0, -4), ray = new(0, 0, 8);
        var terrain = space.Raycast(origin, ray)!.Value;
        var first = space.Raycast(origin, ray, "item")!.Value;
        Assert.Equal(0, terrain.Target.Tile);
        Assert.Equal("z", first.Target.Entity);
        Assert.Equal(.5f, terrain.Fraction);
        Assert.Equal(first.Fraction, terrain.Fraction);
        Assert.Equal(Vector3.Zero, first.Point);
        Assert.Equal(-Vector3.UnitZ, first.Normal);
        for (int i = 0; i < 256; ++i)
            world.Spawn($"far{i}").Add(new CollisionBody3D(new(i + 2, i % 7, -i), "wall", radius: .5f));
        Assert.Equal(terrain, space.Raycast(origin, ray));
        Assert.Equal(first, space.Raycast(origin, ray, "item"));
        Assert.Equal("a", space.Raycast(origin, ray, "item", "z")?.Target.Entity);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4096)]
    public void ThousandCellAxesAndDiagonalUseOnlyIntersectedSubtrees(int count)
    {
        var world = new World();
        var space = Space(world);
        var random = new Random(8714);
        for (int i = 0; i < count; ++i)
        {
            var center = new Vector3(random.Next(2, 999), random.Next(2, 999), random.Next(2, 999));
            if (center.X == center.Y && center.Y == center.Z) center.Z++;
            world.Spawn($"wall{i}").Add(new CollisionBody3D(center, "wall", new(.5f)));
        }
        foreach (var direction in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.One })
        {
            long before = space.BoundsTests;
            Assert.Null(space.Raycast(default, direction * 1000));
            long nodes = space.BoundsTests - before;
            Assert.Equal(0, space.NarrowPhaseTests);
            Assert.InRange(nodes, count == 0 ? 0 : 1, count / 2);
            // Extending past the map increases the enclosing volume by up
            // to a billion times and must not cause any additional work.
            before = space.BoundsTests;
            Assert.Null(space.Raycast(default, direction * 1000000));
            Assert.Equal(nodes, space.BoundsTests - before);
            Assert.Equal(0, space.NarrowPhaseTests);
            log.WriteLine($"1000 per axis {direction}, {count} walls: 0 precise, {nodes} bounds");
        }
    }
}
