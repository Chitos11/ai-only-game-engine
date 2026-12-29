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
}
