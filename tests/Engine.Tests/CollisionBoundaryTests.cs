using System.Numerics;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public sealed class CollisionBoundaryTests
{
    [Fact]
    public void IntegralLayoutsMatchLegacyAtEveryTick()
    {
        var random = new Random(1549);
        for (int scene = 0; scene < 1000; ++scene)
        {
            var world = new World();
            var space = CollisionTests.Space(world, true);
            var walls = Enumerable.Range(0, 20).Select(_ => new Rect2D(random.Next(-80, 81),
                random.Next(-80, 81), random.Next(1, 25), random.Next(1, 25))).ToArray();
            space.RegisterTiles("wall", walls);
            var old = new BoxBody2D(new(random.Next(-50, 51), random.Next(-50, 51)),
                new(random.Next(1, 13), random.Next(1, 13)));
            var body = new CollisionBody2D(old.Center, "player", size: old.Size);
            world.Spawn("p").Add(body);
            for (int tick = 0; tick < 128; ++tick)
            {
                old.Velocity = body.Velocity = new Vector2(random.Next(-10, 11), random.Next(-10, 11));
                var expected = old.Move(walls, 1);
                var actual = space.Move("p", 1);
                Assert.Equal(expected, actual.Blocked);
                Assert.Equal(old.Center, body.Center);
                Assert.Equal(old.Velocity, body.Velocity);
            }
        }
    }

    [Theory]
    [InlineData(3.3f, 1.8f)]
    [InlineData(5.7f, .9f)]
    public void FractionalBoxRemainsOnFloor(float top, float height)
    {
        var world = new World();
        var space = CollisionTests.Space(world, true);
        space.RegisterTiles("wall", [new(-100, top, 200, 1)]);
        var body = new CollisionBody2D(new(0, .3f), "player", size: new(1, height));
        world.Spawn("p").Add(body);
        for (int tick = 1; tick <= 120; ++tick)
        {
            body.Velocity += new Vector2(0, .5f);
            var result = space.Move("p", 1 / 60f);
            space.StepContacts(tick);
            Assert.False(result.StartedOverlapping);
            if (tick < 60) continue;
            Assert.Equal(Contact2D.Down, result.Blocked);
            Assert.Equal(TouchPhase2D.Stay, space.Events[0].Phase);
            Assert.Equal(0, space.OverlapBox(body.Center, body.Size!.Value, [], "wall"));
            Assert.Null(space.CastBox(body.Center, body.Size.Value, Vector2.Zero, "wall"));
            Assert.Null(space.CastBox(body.Center, body.Size.Value, new(1, 0), "wall"));
            Assert.Equal(-Vector2.UnitY, space.CastBox(body.Center, body.Size.Value, Vector2.UnitY, "wall")?.Normal);
        }
        Assert.InRange(top - ((double)body.Center.Y + height / 2), 0, .000001);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GravityAndSlidingAcrossFractionalSeamsKeepContact(bool circle, bool tiles)
    {
        var random = new Random(52444);
        for (int scene = 0; scene < 1000; ++scene)
        {
            var world = new World();
            var space = CollisionTests.Space(world, tiles);
            float top = 3 + random.NextSingle() * 4;
            if (tiles)
                space.RegisterTiles("wall", [new(-32, top, 32, 1), new(0, top, 32, 1)]);
            else
                for (int i = 0; i < 2; ++i)
                    world.Spawn(i == 0 ? "floor0" : "floor1").Add(new CollisionBody2D(new(i * 32 - 16, top + .5f), "wall", size: new(32, 1)));
            float height = .25f + random.NextSingle() * 2.5f;
            Vector2 start = new(-4, .3f);
            var body = circle ? new CollisionBody2D(start, "player", radius: height / 2)
                : new CollisionBody2D(start, "player", size: new(.25f + random.NextSingle() * 2, height));
            world.Spawn("p").Add(body);
            bool grounded = false;
            for (int tick = 0; tick < 240; ++tick)
            {
                float vx = tick / 48 % 2 == 0 ? 10 : -10;
                body.Velocity = new(vx, body.Velocity.Y + .5f);
                var move = space.Move("p", 1 / 60f);
                space.StepContacts(tick);
                bool touching = false;
                foreach (var e in space.Events) touching |= e.Phase != TouchPhase2D.Exit;
                if (move.Blocked == Contact2D.Down) grounded = true;
                if (move.StartedOverlapping || move.Horizontal != null || body.Velocity.X != vx ||
                    grounded && (move.Blocked != Contact2D.Down || !touching || body.Velocity.Y != 0) ||
                    body.Center.Y > top || tick >= 60 && !grounded)
                    Assert.Fail($"Scene {scene}, tick {tick}, top {top}, height {height}, {body.Center}, {move}, touching {touching}");
            }
        }
    }

    [Fact]
    public void HeadlessInspectionKeepsFloorContactSeparateFromOverlap()
    {
        var game = new FallingGame();
        for (int i = 0; i < 120; i++) game.Step(0);
        string hash = game.StateHash();
        var data = GameJson.ToElement(CollisionQuery2D.Read(game, new Dictionary<string, string> { ["--entity"] = "p" }));
        Assert.Equal(0, data.GetProperty("overlaps").GetProperty("total").GetInt32());
        Assert.Equal(0, data.GetProperty("contacts").GetProperty("items")[0].GetProperty("tile").GetInt32());
        Assert.False(data.GetProperty("move").GetProperty("startedOverlapping").GetBoolean());
        Assert.Equal(hash, game.StateHash());
    }

    private sealed class FallingGame : Simulation<int>
    {
        public FallingGame() : base(60)
        {
            CollisionSpace2D.Register(Components);
            var space = CollisionTests.Space(World, true);
            space.RegisterTiles("wall", [new(-100, 3.3f, 200, 1)]);
            World.Spawn("p").Add(new CollisionBody2D(new(0, .3f), "player", size: new(1, 1.8f)));
        }

        protected override void Update(int input)
        {
            World.Find("p").Get<CollisionBody2D>().Velocity += new Vector2(0, .5f);
            var space = CollisionSpace2D.For(World);
            space.Move("p", DeltaSeconds);
            space.StepContacts(Tick + 1);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShapeCastsIgnoreGrazingButDetectInwardMotion(bool circle)
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        world.Spawn("left").Add(new CollisionBody2D(new(0, 10), "wall", size: new(16, 4)));
        world.Spawn("right").Add(new CollisionBody2D(new(16, 10), "wall", size: new(16, 4)));
        CollisionHit2D? Cast(Vector2 start, Vector2 delta) => circle
            ? space.CastCircle(start, 2, delta, "wall") : space.CastBox(start, new(4), delta, "wall");
        Assert.Null(Cast(new(0, 6), new(20, 0)));
        Assert.Null(Cast(new(20, 6), new(-40, 0)));
        Assert.Null(Cast(new(-10, 5), new(0, 10)));
        Assert.Null(Cast(new(0, 6), -Vector2.UnitY));
        var inward = Cast(new(0, 6), new(1, 1))!.Value;
        Assert.Equal(0, inward.Fraction);
        Assert.Equal(-Vector2.UnitY, inward.Normal);
        Assert.Equal("left", space.Raycast(new(-12, 8), new(20, 0))?.Target.Entity);
        Assert.Equal("left", space.Raycast(new(8, 0), new(0, 20))?.Target.Entity);
        if (!circle)
        {
            Assert.Null(Cast(new(-12, 8), new(4, -4)));
            Assert.Null(Cast(new(-10, 6), new(4, -4)));
            Assert.Equal(.5f, Cast(new(-12, 4), new(4, 4))?.Fraction);
        }
    }

    [Fact]
    public void CrossingOneFaceExactlyAsAnotherIsLeftOnlyGrazesTheCorner()
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        world.Spawn("wall").Add(new CollisionBody2D(new(2), "wall", size: new(2)));
        // 1/49 * 49 is slightly below one when rounded to double.
        Assert.Null(space.CastBox(new(-1, 1), new(2), new(49, -49)));
        Assert.NotNull(space.CastBox(new(-1, 1), new(2), new(49, MathF.BitIncrement(-49))));
        Assert.Null(space.CastBox(new(-1, 1), new(2), new(49, MathF.BitDecrement(-49))));
    }

    [Fact]
    public void RoundTangenciesAreOnlyHitsForRays()
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        world.Spawn("disk").Add(new CollisionBody2D(default, "wall", radius: 3));
        Assert.Null(space.CastCircle(new(-8, -5), 2, new(16, 0)));
        Assert.Null(space.CastCircle(new(-3, -4), 2, new(4, -3)));
        Assert.Null(space.CastBox(new(-8, -5), new(4), new(16, 0)));
        Assert.Equal(.5f, space.Raycast(new(-8, -3), new(16, 0))?.Fraction);
        Assert.Equal(0, space.CastCircle(new(-3, -4), 2, new(3, 4))?.Fraction);
        Assert.NotNull(space.CastCircle(new(-8, MathF.BitIncrement(-5)), 2, new(16, 0)));
    }
}
