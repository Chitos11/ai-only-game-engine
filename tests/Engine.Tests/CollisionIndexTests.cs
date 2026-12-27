using System.Numerics;
using Engine.Core;
using Engine.TwoD;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class CollisionIndexTests(ITestOutputHelper log)
{
    [Fact]
    public void ChangingUnitsDoesNotCollapseTheGrid()
    {
        long min = long.MaxValue, max = 0;
        foreach (float size in new[] { .25f, .375f, .5f, 1, 1.625f, 2, 4, 7.75f, 8, 16, 32 })
        {
            var world = new World();
            var space = CollisionTests.Space(world);
            for (int i = 0; i < 2500; ++i)
            {
                var center = new Vector2(i % 50 - 25, (i / 50 - 25) * 1.25f) * size;
                bool moving = i % 5 == 0;
                world.Spawn($"e{i}").Add(new CollisionBody2D(center, moving ? "player" : "wall", size: new(size))
                    { Velocity = new(0, size / 16) });
            }
            for (int i = 0; i < 2500; i += 5) space.Move($"e{i}", .1f);
            space.StepContacts(1);
            Assert.Equal(950, space.Events.Length);
            log.WriteLine($"size {size}: {space.NarrowPhaseTests} narrow tests");
            min = Math.Min(min, space.NarrowPhaseTests);
            max = Math.Max(max, space.NarrowPhaseTests);
        }
        Assert.InRange(min, 950, 250000);
        Assert.InRange(max, min, min * 3);
    }

    [Theory]
    [InlineData(250)]
    [InlineData(2500)]
    public void OnlyChangedBodiesAreRegisteredAgain(int count)
    {
        var world = new World();
        var space = CollisionTests.Space(world);
        for (int i = 0; i < count; ++i)
            world.Spawn($"w{i}").Add(new CollisionBody2D(new(4 * i, 0), "wall", size: new(2)));
        Assert.Equal(1, space.OverlapCircle(default, 1, [], "wall"));
        Assert.Equal(count, space.GridInsertions);
        for (int i = 0; i < 20; ++i)
        {
            var before = space.GridInsertions;
            var bullet = new CollisionBody2D(new(-10, 0), "player", radius: 1) { Velocity = new(.5f, 0) };
            world.Spawn("bullet").Add(bullet);
            space.Move("bullet", 1);
            Assert.Equal(-9.5f, bullet.Center.X);
            Assert.Equal(before + 1, space.GridInsertions);
            world.Remove("bullet");
            Assert.Equal(0, space.OverlapCircle(new(-10, 0), 1, []));
            Assert.Equal(before + 1, space.GridInsertions);
            world.Find($"w{i}").Add(i);
            space.OverlapCircle(default, 1, []);
            Assert.Equal(before + 1, space.GridInsertions);
        }
        world.ForEach((Entity _, ref CollisionBody2D body, ref int index) =>
        {
            if (index == 0) body = new(new(-10, 0), "wall", size: new(4));
        });
        Assert.Equal(0, space.OverlapCircle(default, 1, []));
        Assert.Equal(1, space.OverlapCircle(new(-10, 0), 1, []));
        Assert.Equal(count + 21, space.GridInsertions);
        log.WriteLine($"{count} walls, 20 spawns + removals + unrelated additions, 1 replacement: {space.GridInsertions - count} insertions");
    }

    private sealed class Scene : Simulation<int>
    {
        public Scene() : base(60) => CollisionSpace2D.Register(Components);
        protected override void Update(int input) { }
    }

    [Fact]
    public void IncrementalAndRestoredIndicesAgreeOnTiesAndPairOrder()
    {
        var game = new Scene();
        var world = game.World;
        var space = CollisionTests.Space(world, true);
        Rect2D[] tiles = [new(-2, -2, 4, 4)];
        space.RegisterTiles("wall", tiles);
        var first = world.Spawn("z");
        world.Spawn("a").Add(new CollisionBody2D(default, "player", radius: 1));
        world.Spawn("b").Add(new CollisionBody2D(default, "wall", size: new(4)));
        space.StepContacts(1);
        first.Add(new CollisionBody2D(default, "wall", size: new(10000)));
        world.Remove("b");
        world.Spawn("b").Add(new CollisionBody2D(default, "wall", radius: .125f));
        space.Teleport("a", new(1000, -5));
        space.Teleport("a", default);
        var copy = new Scene();
        copy.RestoreSnapshot(game.SaveSnapshot());
        var restored = CollisionSpace2D.For(copy.World);
        restored.RegisterTiles("wall", tiles);
        foreach (var index in new[] { space, restored })
        {
            var hits = new CollisionTarget2D[4];
            Assert.Equal(4, index.OverlapCircle(default, 1, hits));
            Assert.Equal(0, hits[0].Tile);
            Assert.Equal(new[] { "z", "a", "b" }, hits.Skip(1).Select(t => t.Entity));
            Assert.Equal(0, index.CastBox(default, new(1), new(10, 0))?.Target.Tile);
            index.StepContacts(2);
        }
        Assert.Equal(restored.Events.ToArray(), space.Events.ToArray());
        Assert.Equal(new[] { TouchPhase2D.Stay, TouchPhase2D.Enter, TouchPhase2D.Exit, TouchPhase2D.Enter },
            space.Events.ToArray().Select(e => e.Phase));
    }
}
