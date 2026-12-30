using System.Numerics;
using Engine.Core;
using Engine.ThreeD;
using static Engine.Tests.CollisionScene3DTests;

namespace Engine.Tests;

public sealed class CollisionSeam3DTests
{
    private static CollisionSpace3D Walls(World world, bool tiles, params Box3D[] walls)
    {
        var space = Space(world, tiles);
        if (tiles) space.RegisterTiles("wall", walls);
        else for (int i = 0; i < walls.Length; i++)
            world.Spawn($"wall{i}").Add(new CollisionBody3D(walls[i].Center, "wall", walls[i].Size));
        return space;
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void CrossDifferentThicknessesWithoutCatchingOrLosingContact(bool sphere, bool tiles)
    {
        var random = new Random(8376);
        for (int i = 0; i < 1000; ++i)
        {
            // Local X crosses the seam. Rotate the support into floors, ceilings and walls.
            int turn = i % 3;
            Vector3 Rot(float x, float y, float z) => turn switch
            {
                0 => new(x, y, z), 1 => new(z, x, y), _ => new(y, z, x)
            };
            int sign = i / 3 % 2 == 0 ? 1 : -1;
            float offset = i / 6 % 2 == 0 ? 0 : 1000;
            float Number() => i / 12 % 2 == 0 ? random.Next(1, 36) / 10f : .1f + random.NextSingle() * 3.5f;
            float surface = offset + (i == 0 ? -.1f : Number() - 1.8f);
            Box3D Slab(int side, float thickness) => new(
                Rot(offset + side * 10, surface - sign * thickness / 2, 0), Rot(20, thickness, 20));
            var world = new World();
            var space = Walls(world, tiles, Slab(-1, i == 0 ? 1.5f : Number()), Slab(1, i == 0 ? .5f : Number()));
            var start = Rot(offset - 3, surface + sign * 1.2f, 0);
            var size = Rot(1, 1.4f, 1);
            var body = sphere ? new CollisionBody3D(start, "player", radius: .7f) : new(start, "player", size);
            world.Spawn("p").Add(body);
            int normal = (turn + 1) % 3;
            bool landed = false;
            for (int tick = 1; tick <= 120; tick++)
            {
                body.Velocity = Rot(4, body.Velocity[normal] - sign * .5f, 0);
                var move = space.Move("p", 1 / 60f);
                space.StepContacts(tick);
                landed |= move.Blocked != Contact3D.None;
                bool contact = false;
                foreach (var e in space.Events) contact |= e.Phase != TouchPhase3D.Exit;
                if (move.StartedOverlapping || body.Velocity[turn] != 4 ||
                    landed && (!contact || body.Velocity[normal] != 0) || !landed && tick > 20)
                    Assert.Fail($"Scene {i}, tick {tick}, {body.Center}, {move}, contact {contact}");
                if (tick is 30 or 45 or 60)
                {
                    var p = body.Center;
                    Assert.Equal(0, sphere ? space.OverlapSphere(p, .7f, [], "wall") : space.OverlapBox(p, size, [], "wall"));
                    var along = Rot(4, 0, 0);
                    Assert.Null(sphere ? space.CastSphere(p, .7f, along, "wall") : space.CastBox(p, size, along, "wall"));
                }
            }
            Assert.InRange(body.Center[turn] - offset, 4.99f, 5.01f);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RoundedBoxJoinsAreClosedToRaysInEveryOrientation(bool tiles)
    {
        var random = new Random(486);
        for (int i = 0; i < 15000; i++)
        {
            int turn = i % 3;
            Vector3 Rot(float x, float y, float z) => turn switch
            {
                0 => new(x, y, z), 1 => new(z, x, y), _ => new(y, z, x)
            };
            // Construct the intended decimal join before rounding the centers.
            double seam = i == 0 ? 1.4 : random.Next(-80, 81) / 10.0 + (i % 2 == 0 ? 0 : 1000);
            double width = i == 0 ? .7 : random.Next(1, 61) / 10.0;
            Box3D Tile(int side) => new(Rot((float)(seam + side * width / 2), 0, 0), new((float)width));
            var space = Walls(new World(), tiles, Tile(-1), Tile(1));
            float x = (float)seam;
            foreach (var dy in new[] { 0, 5 })
            {
                var hit = space.Raycast(Rot(x, -dy, -5), Rot(0, dy * 2, 10));
                Assert.NotNull(hit);
                if (tiles) Assert.Equal(0, hit.Value.Target.Tile);
                else Assert.Equal("wall0", hit.Value.Target.Entity);
            }
            Assert.Equal(0, space.Raycast(Rot(x, 0, 0), default)?.Fraction);
        }
    }

    [Fact]
    public void DiagonalRayIncludesARoundedCornerButARealGapStaysOpen()
    {
        var space = Walls(new World(), true, new Box3D(new(1.05f, 0, 0), new(.7f)));
        Assert.NotNull(space.Raycast(new(.4f, 0, -1.35f), new(2, 0, 2)));
        var gap = Walls(new World(), true, new(new(-.5005f, 0, 0), Vector3.One),
            new(new(.5005f, 0, 0), Vector3.One));
        Assert.Null(gap.Raycast(new(0, 0, -5), new(0, 0, 10)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ARealMillimeterStepStillBlocksNearZero(bool sphere)
    {
        var w = new World();
        var space = Walls(w, true, new(new(-10, -.85f, 0), new(20, 1.5f, 20)),
            new(new(10, -.349f, 0), new(20, .5f, 20)));
        Vector3 start = new(-3, .6f, 0), size = new(1, 1.4f, 1), along = new(8, 0, 0);
        var body = sphere ? new CollisionBody3D(start, "player", radius: .7f) : new(start, "player", size);
        w.Spawn("p").Add(body);
        body.Velocity = along;
        Assert.Equal(1, space.Move("p", 1).Horizontal?.Tile);
        var cast = sphere ? space.CastSphere(start, .7f, along, "wall") : space.CastBox(start, size, along, "wall");
        Assert.Equal(1, cast?.Target.Tile);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundedContactIsNeitherAnOverlapNorAnObstacleWhenSliding(bool sphere)
    {
        Vector3 start = new(1, MathF.BitDecrement(.6f), 0), size = new(1, 1.4f, 1);
        var world = new World();
        var space = Walls(world, true, new Box3D(new(0, -.35f, 0), new(10, .5f, 10)));
        var body = sphere ? new CollisionBody3D(start, "player", radius: .7f) : new(start, "player", size);
        world.Spawn("p").Add(body);
        space.StepContacts(0);
        Assert.Equal(TouchPhase3D.Enter, Assert.Single(space.Events.ToArray()).Phase);
        Assert.Equal(0, sphere ? space.OverlapSphere(start, .7f, [], "wall") : space.OverlapBox(start, size, [], "wall"));
        CollisionHit3D? Cast(Vector3 d) => sphere ? space.CastSphere(start, .7f, d, "wall")
            : space.CastBox(start, size, d, "wall");
        Assert.Null(Cast(Vector3.UnitX));
        Assert.Null(Cast(Vector3.UnitY));
        Assert.Equal(0, Cast(-Vector3.UnitY)?.Fraction);
        body.Velocity = Vector3.UnitX - Vector3.UnitY;
        var move = space.Move("p", 1);
        Assert.False(move.StartedOverlapping);
        Assert.Equal(Contact3D.Down, move.Blocked);
        space.StepContacts(1);
        Assert.Equal(TouchPhase3D.Stay, Assert.Single(space.Events.ToArray()).Phase);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void ThickAndThinSlabsKeepSupportInBothDirections(bool sphere, bool tiles)
    {
        var random = new Random(2207);
        for (int i = 0; i < 600; i++)
        {
            int turn = i % 3, sign = i / 3 % 2 == 0 ? 1 : -1;
            Vector3 Rot(float x, float y, float z) => turn switch
            {
                0 => new(x, y, z), 1 => new(z, x, y), _ => new(y, z, x)
            };
            float surface = i == 0 ? .2f : random.Next(-20, 21) / 10f;
            float thick = i == 0 ? 20 : i < 13 ? 100 : random.Next(50, 1001) / 10f;
            float thin = i == 0 ? .2f : random.Next(1, 6) / 10f;
            Box3D Slab(int side, float size) =>
                new(Rot(side * 5, (float)(surface - sign * (double)size / 2), 0), Rot(10, size, 10));
            var world = new World();
            var space = Walls(world, tiles, Slab(-1, thick), Slab(1, thin));
            float radius = i == 0 ? .5f : random.Next(1, 21) / 20f;
            var start = Rot(-1.5f, surface + sign * (radius + .1f), 0);
            var body = sphere ? new CollisionBody3D(start, "player", radius: radius)
                : new CollisionBody3D(start, "player", new(radius * 2));
            world.Spawn("p").Add(body);
            int normal = (turn + 1) % 3;
            for (int tick = 1; tick <= 120; tick++)
            {
                float along = tick <= 60 ? 3 : -3;
                body.Velocity = Rot(along, body.Velocity[normal] - sign * .5f, 0);
                var result = space.Move("p", 1 / 60f);
                space.StepContacts(tick);
                bool touching = false;
                foreach (var e in space.Events) touching |= e.Phase != TouchPhase3D.Exit;
                if (result.StartedOverlapping || body.Velocity[turn] != along ||
                    tick > 8 && (!touching || body.Velocity[normal] != 0))
                    Assert.Fail($"Scene {i}, tick {tick}, {surface}, {thick}/{thin}, {radius}, {body.Center}, {result}");
                if (tick == 60) Assert.Equal(1.5f, body.Center[turn], 4);
                if (tick == 120) Assert.Equal(-1.5f, body.Center[turn], 4);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossingOntoAThinFloorCannotPushTheMoverThroughTheCeiling(bool sphere)
    {
        var world = new World();
        var space = Walls(world, true, new(new(-5, -49.9f, 0), new(10, 100, 10)),
            new(new(5, .05f, 0), new(10, .1f, 10)), new(new(5, 1.599999f, 0), new(10, 1, 10)));
        Vector3 start = new(-1.5f, .5999984741210938f, 0);
        var body = sphere ? new CollisionBody3D(start, "player", radius: .5f) : new(start, "player", Vector3.One);
        world.Spawn("p").Add(body);
        body.Velocity = new(3, 0, 0);
        Assert.Equal(Contact3D.None, space.Move("p", 1).Blocked);
        Assert.Equal(start + body.Velocity, body.Center);
        Assert.Equal(0, space.OverlapBox(body.Center, Vector3.One, [], "wall"));

        body.Velocity = new(.1f, 5, 0);
        var move = space.Move("p", 1);
        Assert.False(move.StartedOverlapping);
        Assert.Equal(Contact3D.Up, move.Blocked);
        Assert.Equal(2, move.Vertical?.Tile);
        Assert.InRange(body.Center.Y, .59999f, .60001f);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, .000001f)]
    [InlineData(true, .000001f)]
    [InlineData(false, .0001f)]
    [InlineData(true, .0001f)]
    public void WalkThroughTightTunnelsWithMixedThicknesses(bool sphere, float gap)
    {
        var random = new Random(25921);
        var tunnel = new Box3D[8];
        float tolerance = gap / 2 + .00001f;
        for (int i = 0; i < 1000; i++)
        {
            int forward = i % 2 == 0 ? 0 : 2;
            int side = 2 - forward;
            Vector3 Axes(float along, float y, float across) => forward == 0
                ? new(along, y, across) : new(across, y, along);
            float radius = random.Next(2, 25) / 20f;
            float height = random.Next(-30, 31) / 10f, width = random.Next(-30, 31) / 10f;
            for (int face = 0; face < 4; face++)
            {
                // Each of the four sides alternates between a thick and a thin slab.
                int thick = random.Next(2);
                for (int part = 0; part < 2; part++)
                {
                    float depth = part == thick ? random.Next(50, 1001) / 10f : random.Next(1, 21) / 10f;
                    float offset = (face % 2 == 0 ? -1 : 1) * (radius + gap / 2 + depth / 2);
                    float along = part == 0 ? -5 : 5;
                    tunnel[2 * face + part] = face < 2
                        ? new(Axes(along, height + offset, width), Axes(10, depth, 10))
                        : new(Axes(along, height, width + offset), Axes(10, 10, depth));
                }
            }
            var world = new World();
            var space = Walls(world, i % 4 < 2, tunnel);
            var start = Axes(-3, height, width);
            var body = sphere ? new CollisionBody3D(start, "player", radius: radius)
                : new(start, "player", new(radius * 2));
            world.Spawn("p").Add(body);
            var first = Axes(4, -.5f, -.5f);
            var second = Axes(4, -.5f, .5f);
            var expected = Axes(4, 0, 0);
            for (int tick = 0; tick < 96; tick++)
            {
                body.Velocity = tick < 48 ? first : second;
                var move = space.Move("p", 1 / 60f);
                if (move.StartedOverlapping || body.Velocity != expected ||
                    Math.Abs(body.Center.Y - height) > tolerance ||
                    Math.Abs(body.Center[side] - width) > tolerance)
                    Assert.Fail($"Scene {i}, tick {tick}, {start}, {radius}, {body.Center}, {move}");
            }
            Assert.Equal(3.4f, body.Center[forward], 4);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FlatContactIncludesSmallGapsButNotAMillimeter(bool sphere)
    {
        var world = new World();
        var space = Walls(world, true, new Box3D(new(0, -.5f, 0), new(4, 1, 4)));
        var start = new Vector3(0, .50004f, 0);
        var body = sphere ? new CollisionBody3D(start, "player", radius: .5f) : new(start, "player", Vector3.One);
        world.Spawn("p").Add(body);
        space.StepContacts(0);
        Assert.Equal(TouchPhase3D.Enter, Assert.Single(space.Events.ToArray()).Phase);
        space.Teleport("p", new(0, .501f, 0));
        space.StepContacts(1);
        Assert.Equal(TouchPhase3D.Exit, Assert.Single(space.Events.ToArray()).Phase);
        body.Velocity = new(0, -.0005f, 0);
        Assert.Equal(Contact3D.None, space.Move("p", 1).Blocked);
    }

    [Fact]
    public void SphereSlidesOverTheIncomingTileBeforeItsCenterClearsTheJoin()
    {
        var world = new World();
        var space = Walls(world, true, new(new(-1, -.5f, 0), new(2, 1, 2)),
            new(new(1, -.49997f, 0), new(2, 1, 2)));
        var ball = new CollisionBody3D(new(-.01f, .5f, 0), "player", radius: .5f);
        world.Spawn("p").Add(ball);
        ball.Velocity = new(.009f, 0, 0);
        Assert.Null(space.CastSphere(ball.Center, .5f, Vector3.UnitX, "wall"));
        Assert.Equal(Contact3D.None, space.Move("p", 1).Blocked);
        Assert.True(ball.Center.X < 0);
        Assert.Equal(0, space.OverlapSphere(ball.Center, .5f, [], "wall"));
        ball.Velocity = new(.01f, 0, 0);
        var move = space.Move("p", 1);
        Assert.False(move.StartedOverlapping);
        Assert.Equal(Contact3D.None, move.Blocked);
        Assert.Equal(.5f, ball.Center.Y);
    }

    [Fact]
    public void TheFlatFaceAllowanceDoesNotApplyToARoundedEdge()
    {
        var world = new World();
        var space = Walls(world, true, new Box3D(new(-.5f, -.5f, 0), Vector3.One));
        Vector3 outward = new(.6f, .8f, 0);
        var ball = new CollisionBody3D(outward * .50001f, "player", radius: .5f);
        world.Spawn("p").Add(ball);
        space.StepContacts(0);
        Assert.True(space.Events.IsEmpty);
        Assert.Equal(1, space.OverlapSphere(outward * .49999f, .5f, [], "wall"));
        space.Teleport("p", outward * .5f);
        for (int tick = 1; tick <= 32; tick++)
        {
            ball.Velocity = -outward;
            var move = space.Move("p", .1f);
            Assert.False(move.StartedOverlapping);
            Assert.Equal(Contact3D.Left | Contact3D.Down, move.Blocked);
            Assert.InRange(ball.Center.Length(), .499999f, .500001f);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GravityDoesNotPinTheBallToAShallowTileEdge(bool alongZ)
    {
        Vector3 Axes(float x, float y, float z) => alongZ ? new(z, y, x) : new(x, y, z);
        var world = new World();
        var space = Walls(world, true, new(Axes(-1, -.5f, 0), new(2, 1, 2)),
            new(Axes(1, -.49997f, 0), new(2, 1, 2)));
        var ball = new CollisionBody3D(Axes(-.01f, .5f, 0), "player", radius: .5f);
        world.Spawn("p").Add(ball);
        for (int tick = 0; tick < 20; tick++)
        {
            ball.Velocity = Axes(.001f, -.1f, 0);
            var move = space.Move("p", 1);
            Assert.False(move.StartedOverlapping);
            Assert.Equal(Contact3D.Down, move.Blocked);
        }
        Assert.Equal(.01f, ball.Center[alongZ ? 2 : 0], 5);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BallFollowsRoundedGridLinesAndCrossesFourTileCorners(bool mixed)
    {
        const float cell = .7f, top = -.2f, radius = .21f;
        var random = new Random(1843);
        for (int i = 0; i < 48; i++)
        {
            var floor = new Box3D[16];
            for (int tile = 0; tile < floor.Length; tile++)
            {
                float depth = !mixed ? .4f : tile / 4 % 2 == 0
                    ? random.Next(50, 1001) / 10f : random.Next(1, 21) / 10f;
                // Round decimal centers independently. At x = 1.4 the two
                // adjacent cores can both end just short of the center.
                float x = (float)((tile % 4 + .5) * .7), z = (float)((tile / 4 + .5) * .7);
                floor[tile] = new(new(x, top - depth / 2, z), new(cell, depth, cell));
            }
            var world = new World();
            var space = Walls(world, i % 2 == 0, floor);
            var ball = new CollisionBody3D(default, "player", radius: radius);
            world.Spawn("p").Add(ball);
            foreach (var (offset, diagonal) in new[] { (0f, false), (.001f, false), (cell / 4, false), (-1.05f, true) })
            {
                space.Teleport("p", new(1.4f + offset, top + radius, .35f));
                for (int tick = 0; tick < 240; tick++)
                {
                    ball.Velocity = new(diagonal ? .525f : 0, -.3f, .525f);
                    var move = space.Move("p", 1f / 60);
                    if (move.StartedOverlapping || move.Blocked != Contact3D.Down)
                        Assert.Fail($"Scene {i} offset {offset} tick {tick} at {ball.Center}: {move}");
                }
                Assert.Equal(2.45f, ball.Center.Z, 4);
                if (diagonal) Assert.Equal(2.45f, ball.Center.X, 4);
            }
        }
    }
}
