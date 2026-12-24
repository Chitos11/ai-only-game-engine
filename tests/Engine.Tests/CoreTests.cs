using System.Numerics;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public class CoreTests
{
    [Fact]
    public void IdsAreUniqueAndIterationUsesSpawnOrder()
    {
        var world = new World();
        var first = world.Spawn("z").Add("one");
        world.Spawn("a").Add("two");
        Assert.Same(first, world.Find("z"));
        Assert.Equal(["one", "two"], world.Components<string>());
        Assert.Throws<ArgumentException>(() => world.Spawn("z"));
        Assert.Throws<InvalidOperationException>(() => first.Add("other"));
        Assert.True(world.Remove("z"));
        Assert.False(world.Remove("z"));
        Assert.Throws<KeyNotFoundException>(() => world.Find("z"));
        Assert.Single(world.Entities);
    }

    [Fact]
    public void CoreHasNoDependencyOnGeometryOrPresentation()
    {
        var refs = typeof(World).Assembly.GetReferencedAssemblies().Select(item => item.Name);
        Assert.DoesNotContain(refs, name => name is "Engine.TwoD" or "Engine.ThreeD" or "Engine.Windows"
            or "System.Windows.Forms" or "System.Drawing.Common" or "System.Numerics.Vectors");
    }

    [Fact]
    public void SameElapsedTimeGivesSameStepCountWithDifferentFrameSizes()
    {
        var clock = new FixedStepClock(60);
        int total = Enumerable.Range(0, 1000).Sum(_ => clock.Advance(TimeSpan.FromMilliseconds(1)));
        Assert.Equal(60, total);
        Assert.Equal(total, clock.Advance(TimeSpan.FromSeconds(1)));
        Assert.Equal(0, clock.Advance(TimeSpan.FromMilliseconds(16)));
        clock.Reset();
        Assert.Equal(0, clock.Advance(TimeSpan.FromMilliseconds(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.Advance(TimeSpan.FromTicks(-1)));
    }

    [Fact]
    public void ClampStopsOnlyOutwardMotionAndBouncePreservesOvershoot()
    {
        var world = new World();
        var clamped = new CircleBody2D(new(5, 5), 1) { Velocity = new(-8, 2) };
        var bouncing = new CircleBody2D(new(5, 5), 1, EdgeMode.Bounce) { Velocity = new(25, -4) };
        world.Spawn("a").Add(clamped);
        world.Spawn("b").Add(bouncing);
        new Bounds2D(10, 10).Move(world, 1);
        Assert.Equal(new Vector2(1, 7), clamped.Position);
        Assert.Equal(new Vector2(0, 2), clamped.Velocity);
        Assert.Equal(new Vector2(4, 1), bouncing.Position);
        Assert.Equal(new Vector2(-25, 4), bouncing.Velocity);
    }

    [Fact]
    public void CircleContactIncludesTangency()
    {
        var a = new CircleBody2D(Vector2.Zero, 2);
        var b = new CircleBody2D(new(3, 4), 3);
        Assert.True(a.Touches(b));
        b.Position += Vector2.One;
        Assert.False(a.Touches(b));
    }
}
