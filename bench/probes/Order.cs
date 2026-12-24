using Engine.Core;

namespace Pilot;

public class Order
{
    [Fact]
    public void first() => Check(false);

    [Fact]
    public void middle() => Check(true);

    private static void Check(bool escort)
    {
        var world = new World();
        if (escort) world.Spawn("escort").Add(0).Add("E");
        world.Spawn("retired").Add(1).Add("A");
        var veteran = world.Spawn("veteran").Add("B");
        world.Spawn("rookie").Add(3).Add("C");
        world.Spawn("solo").Add(4);
        world.Remove("retired");
        veteran.Add(2);
        var joined = new List<int>();
        world.ForEach<int, string>((Entity _, ref int id, ref string name) => joined.Add(id));
        int[] expected = escort ? [0, 2, 3, 4] : [2, 3, 4];
        Assert.Equal(expected, world.Components<int>());
        Assert.Equal(expected[..^1], joined);
        Assert.Equal(2, veteran.Get<int>());
    }
}
