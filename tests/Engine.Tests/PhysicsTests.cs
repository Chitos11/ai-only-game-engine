using System.Numerics;
using Engine.Physics2D;

namespace Engine.Tests;

public class PhysicsTests
{
    [Fact]
    public void ShapeCastsCatchGlancingHitsThatTheCenterRayMisses()
    {
        var world = new PhysicsWorld2D(Vector2.Zero);
        var wall = world.Create("wall", new(4, 1)).Box(new(1, 1));
        Assert.Null(world.Raycast(Vector2.Zero, new(8, 0)));
        var box = world.BoxCast(Vector2.Zero, new(8, 0), new(2));
        Assert.Same(wall, box!.Value.Collider);
        Assert.InRange(box.Value.Fraction, .30f, .32f);
        Assert.True(box.Value.Normal.X < -.98f);
        var circle = world.CircleCast(Vector2.Zero, new(8, 0), 1);
        Assert.InRange(circle!.Value.Fraction, .32f, .35f);
        Assert.True(circle.Value.Normal.Y < -.3f);
        Assert.Null(world.CircleCast(Vector2.Zero, new(8, 0), .25f));
        Assert.Equal(0, world.CircleCast(new(4, 1), new(8, 1), .2f)!.Value.Fraction);
    }

    [Fact]
    public void MovingPlatformsCapsulesAndHingesUseTheSameWorld()
    {
        var world = new PhysicsWorld2D(Vector2.Zero);
        var lift = world.Create("lift", Vector2.Zero, Motion.Kinematic);
        lift.Box(new(4, 1));
        lift.Velocity = Vector2.UnitX;
        var body = world.Create("weight", new(0, 2), Motion.Dynamic);
        body.Capsule(2, .4f);
        world.Hinge(lift, body, Vector2.Zero);
        for (int i = 0; i < 60; i++) world.Step(1f / 60);
        Assert.Equal(1, lift.Position.X, 4);
        Assert.Equal(2, Vector2.Distance(lift.Position, body.Position), 2);
        Assert.Throws<ArgumentException>(() => world.Hinge(body, body, Vector2.Zero));
        world.Remove(body);
        Assert.Throws<InvalidOperationException>(() => body.Box(Vector2.One));
    }

    [Fact]
    public void GravityLandsOnFilteredEdgeAndReportsNormalAndNearestRay()
    {
        var physics = new PhysicsWorld2D(new(0, 10));
        var floor = physics.Create("floor", new(0, 5)).Edge(new(-8, 0), new(8, 0), layer: 2);
        var hero = physics.Create("player", Vector2.Zero, Motion.Dynamic);
        hero.FixedRotation = true;
        var feet = hero.Box(new(1, 2));
        for (int i = 0; i < 120; i++) physics.Step(1f / 60);
        Assert.InRange(hero.Position.Y, 3.95f, 4.01f);
        var contact = Assert.Single(physics.Contacts);
        Assert.Equal(ContactPhase.Stay, contact.Phase);
        Assert.True(contact.NormalFor(feet).Y < -.99f);
        var ray = physics.Raycast(Vector2.Zero, new(0, 10), mask: 2);
        Assert.Same(floor, ray!.Value.Collider);
        Assert.Equal(5f, ray.Value.Point.Y, 3);
        Assert.Same(feet, physics.Raycast(Vector2.Zero, new(0, 10))!.Value.Collider);
        Assert.Null(physics.Raycast(Vector2.Zero, new(0, 10), mask: 4));
    }

    [Fact]
    public void SensorPairsAreFilteredAndDestructionProducesExactlyOneExit()
    {
        var world = new PhysicsWorld2D(Vector2.Zero);
        var gate = world.Create("gate", Vector2.Zero).Box(new(2), layer: 4, mask: 1, sensor: true);
        var player = world.Create("player", Vector2.Zero, Motion.Dynamic);
        player.Circle(.25f);
        player.Circle(.25f, layer: 2, offset: new(.5f, 0));
        world.Step(.02f);
        var enter = Assert.Single(world.Contacts);
        Assert.Equal(ContactPhase.Enter, enter.Phase);
        Assert.True(enter.Sensor);
        Assert.Same(gate, enter.A);
        world.Step(.02f);
        Assert.Equal(ContactPhase.Stay, Assert.Single(world.Contacts).Phase);
        world.Remove(player);
        world.Step(.02f);
        Assert.Equal(ContactPhase.Exit, Assert.Single(world.Contacts).Phase);
        world.Step(.02f);
        Assert.Empty(world.Contacts);
    }

    [Fact]
    public void ConvexOverlapUsesActualShapeAndRejectsDegenerateInput()
    {
        var world = new PhysicsWorld2D(Vector2.Zero);
        var ramp = world.Create("ramp", new(1, 1));
        var fixture = ramp.Polygon([new(0, 0), new(4, 4), new(0, 4)]);
        Assert.Empty(world.OverlapBox(new(4, 2), new(.4f)));
        Assert.Same(fixture, Assert.Single(world.OverlapBox(new(2, 4), new(.4f))));
        Assert.Same(fixture, Assert.Single(world.OverlapCircle(new(2, 4), .3f)));
        Assert.Throws<ArgumentException>(() => ramp.Polygon([new(0, 0), new(1, 1), new(2, 2)]));
        Assert.Throws<ArgumentException>(() => ramp.Polygon([new(0, 0), new(0, 2), new(1, 1), new(2, 2), new(2, 0)]));
        Assert.Throws<ArgumentException>(() => world.Create("ramp", Vector2.Zero));
        Assert.Throws<ArgumentOutOfRangeException>(() => world.Step(float.NaN));
    }
}
