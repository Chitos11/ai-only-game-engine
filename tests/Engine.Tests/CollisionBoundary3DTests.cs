using System.Numerics;
using Engine.Core;
using Engine.ThreeD;
using static Engine.Tests.CollisionScene3DTests;

namespace Engine.Tests;

public sealed class CollisionBoundary3DTests
{
    [Fact]
    public void LegacyIntegerMovesAgreeForEveryTick()
    {
        var random = new Random(4192);
        Vector3 V(int low, int high) => new(random.Next(low, high), random.Next(low, high), random.Next(low, high));
        for (int scene = 0; scene < 1000; scene++)
        {
            var world = new World();
            var space = Space(world, true);
            var walls = Enumerable.Range(0, 28).Select(_ => new Box3D(V(-45, 46), V(1, 24))).ToArray();
            space.RegisterTiles("wall", walls);
            var old = new BoxBody3D(V(-18, 19), V(1, 13));
            var body = new CollisionBody3D(old.Center, "player", old.Size);
            world.Spawn("p").Add(body);
            for (int tick = 0; tick < 120; tick++)
            {
                old.Velocity = body.Velocity = V(-10, 11);
                var expected = old.Move(walls, 1);
                var result = space.Move("p", 1);
                if (expected != result.Blocked || old.Center != body.Center || old.Velocity != body.Velocity)
                    Assert.Fail($"Scene {scene} tick {tick}: expected {old.Center}, {old.Velocity}, {expected}, got {body.Center}, {body.Velocity}, {result}");
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FractionalBodiesSlideAcrossFourWaySeams(bool sphere, bool tiles)
    {
        var random = new Random(1391);
        var floor = new Box3D[4];
        string[] names = ["f0", "f1", "f2", "f3"];
        for (int scene = 0; scene < 1000; scene++)
        {
            var world = new World();
            var space = Space(world, tiles);
            float y = random.NextSingle() * 6 - 3, height = .1f + random.NextSingle() * 2;
            double surface = y + (double)height / 2;
            for (int i = 0; i < floor.Length; i++)
                floor[i] = new(new((i % 2 * 2 - 1) * 16, y, (i / 2 * 2 - 1) * 16), new(32, height, 32));
            if (tiles) space.RegisterTiles("wall", floor);
            else for (int i = 0; i < 4; i++)
                world.Spawn(names[i]).Add(new CollisionBody3D(floor[i].Center, "wall", floor[i].Size));
            var start = new Vector3(-4, y + 4, -4);
            float radius = .1f + random.NextSingle() * 1.4f;
            var body = sphere ? new CollisionBody3D(start, "player", radius: radius)
                : new CollisionBody3D(start, "player", new(.3f + random.NextSingle(), radius * 2, .3f + random.NextSingle()));
            world.Spawn("p").Add(body);
            bool grounded = false;
            for (int tick = 0; tick < 216; tick++)
            {
                float v = tick / 54 % 2 == 0 ? 9 : -9;
                body.Velocity = new(v, body.Velocity.Y - .75f, scene % 2 == 0 ? v : v * 1.2f);
                var result = space.Move("p", 1 / 60f);
                space.StepContacts(tick);
                bool touching = false;
                foreach (var e in space.Events) touching |= e.Phase != TouchPhase3D.Exit;
                grounded |= result.Blocked.HasFlag(Contact3D.Down);
                if (result.StartedOverlapping || result.Horizontal != null || result.Depth != null ||
                    body.Center.Y - (double)radius < surface ||
                    grounded && (result.Blocked != Contact3D.Down || !touching || body.Velocity.Y != 0) ||
                    !grounded && tick > 50)
                    Assert.Fail($"Scene {scene}, tick {tick}, {body.Center}, {result}, contact {touching}");
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SweepSlidesStopsAtThreePlanesAndSeesEarlierMovers(bool sphere)
    {
        var w = new World();
        var space = Space(w, true);
        space.RegisterTiles("wall", [
            new(new(5, 0, 0), new(.001f, 100, 100)), new(new(0, -5, 0), new(100, .001f, 100)),
            new(new(0, 0, 5), new(100, 100, .001f))]);
        var p = sphere ? new CollisionBody3D(default, "player", radius: 1) : new(default, "player", new(2));
        w.Spawn("p").Add(p);
        var q = new CollisionBody3D(new(-10, 1, 1), "player", radius: 1) { Velocity = new(1000, 0, 0) };
        w.Spawn("q").Add(q);
        p.Velocity = new(90000, 1, 1);
        Assert.Equal(Contact3D.Right, space.Move("p", 1).Blocked);
        Assert.Equal(new Vector3(0, 1, 1), p.Velocity);
        Assert.Equal(3.9995f, p.Center.X, 5);
        var position = p.Center;
        Assert.Equal("p", space.Move("q", 1).Horizontal?.Entity);
        Assert.Equal(position, p.Center);
        Assert.Equal(p.Center.X - 2, q.Center.X, 5);
        p.Velocity = new(1000, -1000, 1000);
        var corner = space.Move("p", 1);
        Assert.Equal(Contact3D.Right | Contact3D.Down | Contact3D.Front, corner.Blocked);
        Assert.Equal(0, corner.Horizontal?.Tile);
        Assert.Equal(1, corner.Vertical?.Tile);
        Assert.Equal(2, corner.Depth?.Tile);
        Assert.Equal(Vector3.Zero, p.Velocity);
        space.Teleport("p", new(5, 0, 0));
        p.Velocity = new(5, 0, 0);
        Assert.True(space.Move("p", 1).StartedOverlapping);
        Assert.Equal(10, p.Center.X);
    }

    [Fact]
    public void RoundingGrazingFacesEdgesAndVertices()
    {
        var w = new World();
        var space = Space(w, true);
        space.RegisterTiles("wall", [new(new(5), new(2)), new(new(7, 5, 5), new(2))]);
        w.Spawn("z").Add(new CollisionBody3D(new(5), "item", new(2)));
        w.Spawn("a").Add(new CollisionBody3D(new(5), "item", new(2)));
        var hit = space.CastSphere(default, 1, new(10))!.Value;
        Assert.Equal(0, hit.Target.Tile);
        Assert.Equal(new Vector3(4), hit.Point);
        Assert.Equal(-1 / MathF.Sqrt(3), hit.Normal.Z, 5);
        Assert.Equal((4 - 1 / MathF.Sqrt(3)) / 10, hit.Fraction, 5);
        Assert.Equal(new Vector3(4, 5, 4), space.CastSphere(new(0, 5, 0), 1, new(10, 0, 10))?.Point);
        Assert.Equal("z", space.Raycast(default, new(10), "item")?.Target.Entity);
        Assert.Equal("a", space.Raycast(default, new(10), "item", "z")?.Target.Entity);
        Assert.Equal(.3f, space.CastBox(default, new(2), new(10))?.Fraction);
        Assert.Null(space.CastBox(new(2, 4, 4), new(2), new(49, -49, 0)));
        Assert.NotNull(space.CastBox(new(2, 4, 4), new(2), new(49, MathF.BitIncrement(-49), 0)));
        Assert.Null(space.CastSphere(new(0, 3, 5), 1, new(10, 0, 0)));
        Assert.Null(space.CastBox(new(0, 3, 5), new(2), new(10, 0, 0)));
        Assert.Equal(0, space.Raycast(new(6, 0, 5), new(0, 10, 0))?.Target.Tile);
        Assert.Equal(0, space.Raycast(new(4), default)?.Fraction);
        Assert.Null(space.CastBox(new(3, 5, 5), new(2), default));
        Assert.Null(space.Raycast(new(3), default));
        Assert.Equal(Vector3.Zero, space.CastSphere(new(5), 1, default)?.Normal);
        Assert.Equal(0, space.OverlapSphere(new(3, 5, 5), 1, []));
        var hits = new CollisionTarget3D[2];
        Assert.Equal(4, space.OverlapBox(default, new(100000), hits));
        Assert.Equal(0, hits[0].Tile);
        Assert.Equal(1, hits[1].Tile);
        w.Spawn("orb").Add(new CollisionBody3D(default, "player", radius: 3));
        Assert.Null(space.CastSphere(new(-8, -5, 0), 2, new(16, 0, 0), "player"));
        Assert.Null(space.CastSphere(new(-3, -4, 0), 2, new(4, -3, 0), "player"));
        Assert.Null(space.CastBox(new(-8, -5, 0), new(4), new(16, 0, 0), "player"));
        Assert.Equal(.5f, space.Raycast(new(-8, -3, 0), new(16, 0, 0), "player")?.Fraction);
        Assert.Equal(0, space.CastSphere(new(-3, -4, 0), 2, new(3, 4, 0), "player")?.Fraction);
        Assert.NotNull(space.CastSphere(new(-8, MathF.BitIncrement(-5), 0), 2, new(16, 0, 0), "player"));
    }

    [Fact]
    public void CameraRayReversesProjectionInPortraitAndLandscape()
    {
        var random = new Random(7865);
        Vector3 V() => new(random.NextSingle() * 8, random.NextSingle() * 8, random.NextSingle() * 8);
        for (int i = 0; i < 500; i++)
        {
            int w = random.Next(160, 1921), h = random.Next(160, 2500);
            var camera = new Camera3D(V(), V(), Vector3.UnitY, .5f + random.NextSingle());
            foreach (var pixel in new Vector2[] { new(w / 2f, h / 2f), default, new(w, 0), new(0, h), new(w, h),
                         new(random.NextSingle() * w, random.NextSingle() * h) })
            {
                var (origin, direction) = camera.ScreenRay(pixel, w, h);
                Assert.Equal(camera.Position, origin);
                Assert.Equal(1, direction.Length(), 5);
                Vector3 point = origin + direction * 10;
                var p = Vector4.Transform(new Vector4(point, 1), camera.ViewProjection(w, h));
                Assert.InRange(MathF.Abs(2 * pixel.X / w - 1 - p.X / p.W), 0, .0001f);
                Assert.InRange(MathF.Abs(1 - 2 * pixel.Y / h - p.Y / p.W), 0, .0001f);
            }
            Vector3 target = camera.Position + (V() - camera.Position) * .01f
                + camera.ScreenRay(new(w / 2f, h / 2f), w, h).Direction * 12;
            Assert.True(camera.TryProject(target, w, h, out var projected));
            var ray = camera.ScreenRay(new(projected.X, projected.Y), w, h);
            Assert.InRange(Vector3.Cross(target - ray.Origin, ray.Direction).Length(), 0, .0001f);
            Assert.Throws<ArgumentOutOfRangeException>(() => camera.ScreenRay(new(w + 1, 0), w, h));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LargeMoverSpawnedBeforeThinFloorKeepsRoundedContacts(bool sphere)
    {
        var world = new World();
        var space = Space(world);
        var start = new Vector3(0, 40, 0);
        var body = sphere ? new CollisionBody3D(start, "player", radius: 32)
            : new CollisionBody3D(start, "player", new(2, 64, 2));
        world.Spawn("p").Add(body);
        world.Spawn("floor").Add(new CollisionBody3D(default, "wall", new(100, .01f, 100)));
        for (int tick = 0; tick < 3; ++tick)
        {
            body.Velocity = new(1, -10, 1);
            var move = space.Move("p", 1);
            Assert.False(move.StartedOverlapping);
            Assert.Equal(Contact3D.Down, move.Blocked);
            space.StepContacts(tick);
            Assert.Equal(tick == 0 ? TouchPhase3D.Enter : TouchPhase3D.Stay,
                Assert.Single(space.Events.ToArray()).Phase);
        }
    }

    [Fact]
    public void InvalidLayerChangeCannotBecomeAnInvisibleWall()
    {
        var world = new World();
        var space = Space(world);
        var body = new CollisionBody3D(default, "wall", new(2));
        world.Spawn("w").Add(body);
        Assert.NotNull(space.Raycast(default, Vector3.One, "wall"));
        Assert.Throws<ArgumentException>(() =>
        {
            body.Layer = "missing";
            space.Raycast(default, Vector3.One, "wall");
        });
        body.Layer = "item";
        Assert.NotNull(space.Raycast(default, Vector3.One, "item"));
    }

    [Fact]
    public void IncrementalOrderSurvivesRebindingAfterASnapshot()
    {
        var game = new IndexGame();
        var world = game.World;
        var space = Space(world, true);
        Box3D[] tiles = [new(default, new(4))];
        space.RegisterTiles("wall", tiles);
        var first = world.Spawn("z");
        world.Spawn("hero").Add(new CollisionBody3D(default, "player", radius: 1));
        world.Spawn("a").Add(new CollisionBody3D(default, "wall", new(4)));
        space.StepContacts(1);
        first.Add(new CollisionBody3D(default, "wall", new(100000)));
        world.Remove("a");
        world.Spawn("a").Add(new CollisionBody3D(default, "wall", radius: .125f));
        space.Teleport("hero", new(90000, -5, 72));
        space.Teleport("hero", default);
        var copy = new IndexGame();
        copy.RestoreSnapshot(game.SaveSnapshot());
        var restored = CollisionSpace3D.For(copy.World);
        restored.RegisterTiles("wall", tiles);
        foreach (var index in new[] { space, restored })
        {
            var hits = new CollisionTarget3D[4];
            Assert.Equal(4, index.OverlapSphere(default, 1, hits));
            Assert.Equal(0, hits[0].Tile);
            Assert.Equal(new[] { "z", "hero", "a" }, hits.Skip(1).Select(t => t.Entity));
            Assert.Equal(0, index.CastBox(default, new(1), new(10, 0, 0))?.Target.Tile);
            index.StepContacts(2);
        }
        Assert.Equal(restored.Events.ToArray(), space.Events.ToArray());
        Assert.Equal(new[] { TouchPhase3D.Stay, TouchPhase3D.Enter, TouchPhase3D.Exit, TouchPhase3D.Enter },
            space.Events.ToArray().Select(e => e.Phase));
        Assert.Equal(game.StateHash(), copy.StateHash());
    }

    private sealed class IndexGame : Simulation<int>
    {
        public IndexGame() : base(60) => CollisionSpace3D.Register(Components);
        protected override void Update(int input) { }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RestoreBeforeSlidingAcrossEightDifferentSlabs(bool sphere)
    {
        float[] heights = [100, .1f, 50, .3f, 5, .4f, 19, .2f];
        var floor = heights.Select((h, i) =>
            new Box3D(new(i - 3.5f, .2f - h / 2, 0), new(1, h, 4))).ToArray();
        var a = new IndexGame();
        var before = Space(a.World, true);
        before.RegisterTiles("wall", floor);
        var p = sphere ? new CollisionBody3D(new(-3.5f, 2, 0), "player", radius: .25f)
            : new CollisionBody3D(new(-3.5f, 2, 0), "player", new(.5f));
        a.World.Spawn("p").Add(p);
        p.Velocity = new(0, -3, 0);
        Assert.Equal(Contact3D.Down, before.Move("p", 1).Blocked);
        before.StepContacts(0);
        var b = new IndexGame();
        b.RestoreSnapshot(a.SaveSnapshot());
        var after = CollisionSpace3D.For(b.World);
        after.RegisterTiles("wall", floor);
        var restored = b.World.Find("p").Get<CollisionBody3D>();
        for (int tick = 1; tick <= 224; tick++)
        {
            // Cross the seam without a normal sweep that could reset height.
            p.Velocity = restored.Velocity = new(tick <= 112 ? .0625f : -.0625f, 0, 0);
            var move = before.Move("p", 1);
            Assert.Equal(Contact3D.None, move.Blocked);
            Assert.False(move.StartedOverlapping);
            Assert.Equal(move, after.Move("p", 1));
            before.StepContacts(tick);
            after.StepContacts(tick);
            Assert.Contains(before.Events.ToArray(), e => e.Phase != TouchPhase3D.Exit);
            Assert.Equal(before.Events.ToArray(), after.Events.ToArray());
            Assert.Equal(a.StateHash(), b.StateHash());
        }
        Assert.Equal(-3.5f, p.Center.X);
    }
}
