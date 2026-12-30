using System.Numerics;
using Engine.Core;
using Engine.ThreeD;
using static Engine.Tests.CollisionScene3DTests;

namespace Engine.Tests;

public sealed class CollisionPressure3DTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundedCornerStopsAllInwardComponents(bool second)
    {
        var world = new World();
        var space = Space(world);
        var ball = second ? new CollisionBody3D(new(3.4f, 0, -.9f), "player", radius: 1.3f)
            : new CollisionBody3D(new(-.09f, -3.7997499f, -2.9156881E-08f), "player", radius: 1);
        var box = second ? new CollisionBody3D(new(2.28f, -2.1508884f, .049999785f), "player", new(.8f, 2.5f, .7f))
            : new CollisionBody3D(new(.6f, -2.4f, -2.2f), "player", new(.9f, 2.4f, 2.5f));
        world.Spawn("p").Add(ball);
        world.Spawn("other").Add(box);
        var v = second ? new Vector3(-1.1f, -1.5f, 1.5f) : new Vector3(.1f, 3.7f, -1.7f);
        for (int tick = 0; tick < 32; tick++)
        {
            ball.Velocity = v;
            var move = space.Move("p", .1f);
            Assert.False(move.StartedOverlapping);
            Assert.Equal(Vector3.Zero, ball.Velocity);
            Assert.Equal(0, space.OverlapSphere(ball.Center, ball.Radius!.Value, [], exclude: "p"));
        }
        ball.Velocity = -v;
        Assert.Equal(Contact3D.None, space.Move("p", .1f).Blocked);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void DecimalThreeFourFiveContactsStayOnTheSurface(bool ball, bool otherBall)
    {
        var world = new World();
        var space = Space(world);
        Vector3 position = ball && otherBall ? new(.3f, .4f, 0) : new(.4f, .5f, 0);
        var mover = ball ? new CollisionBody3D(position, "player", radius: otherBall ? .2f : .5f)
            : new CollisionBody3D(position, "player", new(.2f));
        var wall = otherBall ? new CollisionBody3D(default, "wall", radius: ball ? .3f : .5f)
            : new CollisionBody3D(default, "wall", new(.2f));
        world.Spawn("p").Add(mover);
        world.Spawn("w").Add(wall);
        space.StepContacts(0);
        Assert.Equal(TouchPhase3D.Enter, Assert.Single(space.Events.ToArray()).Phase);
        mover.Velocity = new(-.5f, -.5f, 0);
        var result = space.Move("p", 1);
        Assert.False(result.StartedOverlapping);
        Assert.Equal(Contact3D.Left | Contact3D.Down, result.Blocked);
        space.StepContacts(1);
        Assert.Equal(TouchPhase3D.Stay, Assert.Single(space.Events.ToArray()).Phase);
        mover.Velocity = new(.5f, .5f, 0);
        Assert.Equal(Contact3D.None, space.Move("p", 1).Blocked);
    }

    [Theory]
    [InlineData(0, 32768)]
    [InlineData(1000, 32768)]
    [InlineData(60000, 1024)]
    public void RepeatedPressureDoesNotCreatePenetration(int offset, int scenes)
    {
        var random = new Random(78113);
        float Unit() => random.Next(2, 20) / 10f;
        Vector3 Point() => new(Unit(), Unit(), Unit());
        int blocked = 0;
        Span<double> half = stackalloc double[3];
        for (int i = 0; i < scenes; i++)
        {
            var world = new World();
            var space = Space(world);
            Vector3 center = new Vector3(offset) + Point() - Vector3.One;
            var relative = Point() * new Vector3(i % 2 == 0 ? 1 : -1, i % 7 < 3 ? -1 : 1, i % 5 < 3 ? 1 : -1);
            Vector3 start = center + Vector3.Normalize(relative) * 6;
            var mover = i % 3 == 0 ? new CollisionBody3D(start, "player", Point())
                : new CollisionBody3D(start, "player", radius: Unit());
            var wall = i % 3 == 1 ? new CollisionBody3D(center, "wall", Point())
                : new CollisionBody3D(center, "wall", radius: Unit());
            world.Spawn("p").Add(mover);
            world.Spawn("w").Add(wall);
            // The sizes and radii are immutable. Keep the original double-precision sums.
            for (int axis = 0; axis < 3; axis++)
                half[axis] = ((double)(mover.Size ?? default)[axis] + (wall.Size ?? default)[axis]) * .5;
            double r1 = mover.Radius ?? 0, r2 = wall.Radius ?? 0;
            Vector3 velocity = (center - start + (Point() - Vector3.One) * .5f) * Unit();
            for (int tick = 0; tick < 32; tick++)
            {
                mover.Velocity = velocity;
                var move = space.Move("p", .1f);
                if (move.Blocked != Contact3D.None) blocked++;
                if (move.StartedOverlapping || Penetrates(mover.Center, wall.Center, half, r1, r2))
                    Assert.Fail($"Scene {i}, tick {tick}, {start}, {velocity}, {mover.Center}, {mover.Size}, " +
                        $"{mover.Radius}, {wall.Center}, {wall.Size}, {wall.Radius}, {move}");
            }
        }
        Assert.True(blocked > scenes);
    }

    // Independent geometric check. Penetration depth cannot exceed the
    // length of the combined coordinate error vector.
    private static bool Penetrates(Vector3 a, Vector3 b, ReadOnlySpan<double> half, double r1, double r2)
    {
        double distance = 0, budget = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            double x = a[axis], y = b[axis];
            double scale = Math.Abs(x) + Math.Abs(y) + half[axis] + r1 + r2;
            double error = Math.ScaleB(scale, -23);
            budget += error * error;
            double gap = Math.Max(0, Math.Abs(x - y) - half[axis]);
            distance += gap * gap;
        }
        return r1 + r2 - Math.Sqrt(distance) > Math.Sqrt(budget);
    }

    [Theory]
    [InlineData(true, .000001f, true)]
    [InlineData(false, .000001f, false)]
    [InlineData(false, .001f, true)]
    public void AThickSupportDoesNotHideASphereOrTheOppositeFace(bool sphere, float step, bool blocked)
    {
        var world = new World();
        var space = Space(world);
        world.Spawn("floor").Add(new CollisionBody3D(new(0, -50, 0), "wall", new(10, 100, 10)));
        var obstacle = sphere ? new CollisionBody3D(new(0, -.5f + step, 0), "wall", radius: .5f)
            : new CollisionBody3D(new(0, 1.5f - step, 0), "wall", Vector3.One);
        world.Spawn("obstacle").Add(obstacle);
        var p = new CollisionBody3D(new(-1, .5f, 0), "player", radius: .5f) { Velocity = Vector3.UnitX };
        world.Spawn("p").Add(p);
        var move = space.Move("p", 1);
        Assert.Equal(blocked ? "obstacle" : null, move.Horizontal?.Entity);
        if (!blocked) Assert.Equal(0, p.Center.X);
        Assert.Equal(0, space.OverlapSphere(p.Center, .5f, [], "wall"));
    }

    [Theory]
    [InlineData(1.25f, -2f, .24998f, 1.25f)]
    [InlineData(1.7f, -1.004f, -.25f, .2f)]
    public void AnObliqueApproachStillStopsAtAShallowCorner(float x, float z, float dx, float dz)
    {
        var world = new World();
        var space = Space(world, true);
        space.RegisterTiles("wall", [new(Vector3.Zero, new(2))]);
        var ball = new CollisionBody3D(new(x, 0, z), "player", radius: .5f);
        world.Spawn("p").Add(ball);
        for (int tick = 0; tick < (dx < 0 ? 32 : 1); tick++)
        {
            ball.Velocity = new(dx, 0, dz);
            var move = space.Move("p", 1);
            Assert.False(move.StartedOverlapping);
            Assert.Equal(0, move.Depth?.Tile);
            Vector3 toEdge = ball.Center - new Vector3(1, 0, -1);
            Assert.InRange(toEdge.Length(), .499999f, .500001f);
        }
    }
}
