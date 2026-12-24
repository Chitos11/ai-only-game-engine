using Starter;
using System.Text.Json;

internal static class PilotObserve
{
    private static int[] Read(Demo g) => [g.Room, g.Keys, g.Taken ? 1 : 0, g.Open ? 1 : 0, g.X, (int)g.Tick];

    public static void Main(string[] args)
    {
        var scene = File.ReadAllText(args[0]);
        var failed = new HashSet<string>();
        var frames = new List<int[]>();
        foreach (int[] commands in new int[][] { [1, 1, 4, 2, 2, 1, 4, 2, 4, 3], [2, 5, 5, 6, 3, 7, 2] })
        {
            var inputs = commands.Select(x => new Input(true, (x & 4) > 0, (x & 1) > 0, (x & 2) > 0)).ToArray();
            var game = new Demo(scene);
            int room = 0, keys = 0;
            var taken = new int[2];
            var doors = new int[2];
            for (int n = 0; n <= inputs.Length; n++)
            {
                var frame = Read(game);
                frames.Add(frame);
                if (!frame.SequenceEqual(new[] { room, keys, taken[room], doors[room], n, n })) failed.Add("inventory");
                // Compare independent continuations, even if the submitted inventory itself is wrong.
                var live = new Demo(scene);
                var reused = new Demo(scene);
                foreach (var move in inputs.Take(n))
                {
                    live.Step(move);
                    reused.Step(move);
                }
                var save = reused.SaveSnapshot();
                var fresh = new Demo(scene);
                reused.Step(new Input(true, Swap: true, Take: true));
                fresh.RestoreSnapshot(save);
                reused.RestoreSnapshot(save);
                foreach (var step in new Input[] { default, new(false, true, true), new(false, true, false, true),
                                                   new(false, false, true, true), default })
                {
                    if (!Read(fresh).SequenceEqual(Read(live)) || !Read(reused).SequenceEqual(Read(live)))
                        failed.Add("restore");
                    live.Step(step);
                    fresh.Step(step);
                    reused.Step(step);
                }

                if (n == inputs.Length) break;
                var input = inputs[n];
                if (input.Take && taken[room] == 0) { taken[room] = 1; keys++; }
                if (input.Unlock && doors[room] == 0 && keys > 0) { doors[room] = 1; keys--; }
                if (input.Swap) room = 1 - room;
                game.Step(input);
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { failed, frames }));
    }
}
