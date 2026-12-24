using Engine.Core;
using Starter;
using System.Text.Json;

internal static class PilotObserve
{
    public static void Main(string[] args)
    {
        string scene = File.ReadAllText(args[0]);
        var failed = new HashSet<string>();
        var totals = new List<int>();
        for (int i = 0; i < 128; ++i)
        {
            long seed = i == 127 ? RandomStreams.MaxSeed : i * 65537L;
            var stream = new RandomStreams(seed).GetStream("loot");
            var plain = new Demo(scene);
            var decorated = new Demo(scene);
            plain.World.SetResource(new RandomStreams(seed));
            decorated.World.SetResource(new RandomStreams(seed));
            int coins = 0, particles = 0;
            for (int t = 0; t < 24; t++)
            {
                bool right = (i + t) % 4 != 1;
                int count = (i + t * 3) % 8;
                if (right) coins += stream.NextInt(1, 10);
                particles += count;
                plain.Step(new Input(right));
                decorated.Step(new Input(right, count));
                if (plain.Coins != coins) failed.Add("sequence");
                if (decorated.Coins != plain.Coins) failed.Add("cosmetics");
                if (decorated.Particles != particles || plain.Particles != 0) failed.Add("particles");
            }
            totals.Add(decorated.Coins);
        }
        Console.WriteLine(JsonSerializer.Serialize(new { failed, totals }));
    }
}
