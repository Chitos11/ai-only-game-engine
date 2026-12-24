using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right, int Sparkles = 0);

internal sealed class Treasure
{
    public int Coins { get; set; }
    public int Particles { get; set; }
    public int Hue { get; set; }
}

internal sealed partial class Demo
{
    private Treasure State => World.GetResource<Treasure>();
    public int Coins => State.Coins;
    public int Particles => State.Particles;

    private static void RegisterGame(ComponentRegistry registry)
    {
        RandomStreams.Register(registry);
        registry.RegisterResource<Treasure>("harbor.purse", runtimeOnly: true);
    }

    private void StartRound()
    {
        World.AddResource(new RandomStreams(0));
        World.AddResource(new Treasure());
    }

    private void Advance(Input input)
    {
        var random = World.GetResource<RandomStreams>();
        Effects.Burst(State, random, input.Sparkles);
        if (input.Right) State.Coins += random.GetStream("loot").NextInt(1, 10);
    }
}
