using Engine.Core;

namespace Engine.Tests;

public class HybridTests
{
    private record struct Position(int X);
    private sealed record Velocity(int X);

    [Fact]
    public void EntityApiAndSystemQueriesUseTheSameStorage()
    {
        var world = new World();
        var ship = world.Spawn("ship").Add(new Position(10)).Add(new Velocity(4));
        world.Spawn("static").Add(new Position(20));
        world.Spawn("other").Add(new Velocity(8));

        world.ForEach<Position, Velocity>(static (Entity _, ref Position p, ref Velocity v) => p.X += v.X);
        Assert.Equal(14, ship.Get<Position>().X);
        Assert.Equal(20, world.Find("static").Get<Position>().X);
        Assert.Equal([new Position(14), new Position(20)], world.Components<Position>());
        Assert.Equal(2, world.Read<Velocity>().Length);
        Assert.False(world.Find("other").Has<Position>());
    }

    [Fact]
    public void LateAttachmentAndRemovalPreserveOrderAndNeverReviveAStaleEntity()
    {
        var world = new World();
        var a = world.Spawn("a").Add(new Velocity(1));
        var b = world.Spawn("b").Add(new Position(20)).Add(new Velocity(2));
        var c = world.Spawn("c").Add(new Position(30)).Add(new Velocity(3));
        a.Add(new Position(10));
        Assert.True(world.Remove("b"));
        var replacement = world.Spawn("b").Add(new Position(40)).Add(new Velocity(4));
        Assert.False(b.Has<Position>());
        Assert.Throws<InvalidOperationException>(() => b.Add(new Position(0)));
        Assert.Throws<KeyNotFoundException>(() => b.Get<Velocity>());
        var visited = new List<Entity>();
        world.ForEach<Velocity, Position>((Entity e, ref Velocity v, ref Position p) =>
        {
            visited.Add(e);
            p.X += v.X;
        });
        Assert.Equal([a, c, replacement], visited);
        Assert.Equal([11, 33, 44], world.Components<Position>().Select(p => p.X));
    }

    [Fact]
    public void StructuralChangesDuringQueriesAreRejectedAndExceptionsReleaseTheGuard()
    {
        var world = new World();
        var ship = world.Spawn("ship").Add(new Position(1));
        Assert.Throws<InvalidOperationException>(() =>
            world.ForEach<Position>((Entity _, ref Position p) => world.Remove("ship")));
        Assert.Throws<InvalidOperationException>(() =>
            world.ForEach<Position>((Entity e, ref Position p) => e.Add(new Velocity(1))));
        Assert.Throws<InvalidOperationException>(() =>
            world.ForEach<Position>((Entity _, ref Position p) => world.Spawn("later")));
        Assert.Same(ship, Assert.Single(world.Entities));
        Assert.True(world.Remove("ship"));
        world.Spawn("later");
        world.ForEach<Position>(static (Entity _, ref Position p) => throw new Exception("empty pool"));
    }

    [Fact]
    public void SparseJoinsMatchTheEntityViewAcrossManyStructuralChanges()
    {
        var world = new World();
        for (int i = 0; i < 500; i++)
        {
            var e = world.Spawn($"e{i}");
            if (i % 2 == 0) e.Add(new Position(i));
            if (i % 3 == 0) e.Add(new Velocity(i));
        }
        for (int i = 499; i >= 0; i -= 2) world.Find($"e{i}").Add(new Position(i));
        for (int i = 0; i < 500; i += 7) world.Remove($"e{i}");

        var matches = new List<Entity>();
        world.ForEach<Position, Velocity>((Entity e, ref Position p, ref Velocity v) =>
        {
            Assert.Equal(p.X, v.X);
            matches.Add(e);
        });
        Assert.Equal(world.Entities.Where(e => e.Has<Position>() && e.Has<Velocity>()), matches);
        world.ForEach<Position>(static (Entity _, ref Position p) => p.X++);
        foreach (var e in matches) Assert.Equal(e.Get<Velocity>().X + 1, e.Get<Position>().X);
    }

    [Fact]
    public void SystemsRunInOrderAndStopOnTerminalState()
    {
        var sim = new OrderedSimulation();
        sim.Step(4);
        Assert.Equal(8, sim.Value);
        Assert.Throws<InvalidOperationException>(() => sim.RegisterLateSystem());
        sim.Step(2);
        sim.Step(10);
        Assert.Equal(10, sim.Value);
        Assert.Equal(2, sim.Tick);
    }

    private sealed class OrderedSimulation : SystemSimulation<int>
    {
        public int Value { get; private set; }
        public override bool Finished => Value >= 10;
        public OrderedSimulation() : base(60)
        {
            AddSystem(input => Value += input);
            AddSystem(_ => Value *= 2);
        }
        public void RegisterLateSystem() => AddSystem(_ => Value++);
    }
}
