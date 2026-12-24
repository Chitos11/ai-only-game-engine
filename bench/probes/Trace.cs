using System.Text.Json;
using Engine.Core;
using Starter;

internal static class PilotObserve
{
    public static void Main(string[] args)
    {
        var failed = new HashSet<string>();
        string scene = File.ReadAllText(args[0]);
        void Route(IEnumerable<Input> moves, string label)
        {
            var game = new Demo(scene);
            int cargo = 0, delivered = 0, x = 0;
            long tick = 0;
            foreach (var step in moves)
            {
                cargo += step.Receive;
                if (step.Dispatch) { delivered += cargo; cargo = 0; }
                if (step.Right) x++;
                tick++;
                game.Step(step);
                var stock = GameJson.ToElement(game.Snapshot(null)).GetProperty("game");
                if (game.X != x || game.Tick != tick || stock.GetProperty("cargo").GetInt32() != cargo
                    || stock.GetProperty("delivered").GetInt32() != delivered
                    || game.Finished != (x == game.Goal)) failed.Add(label);
            }
        }

        var replay = Replay<Input>.Read(args[1]);
        Route(replay.Inputs.SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)), "night");
        foreach (int size in new[] { 2, 4, 7 })
            Route([new(true, 3), default, new(false, size, true), new(true, 2, true),
                   new(true, 0, true), new(false, 2)], "exchange");
        Console.WriteLine(JsonSerializer.Serialize(new { failed }));
    }
}
