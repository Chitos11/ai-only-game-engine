using System.Numerics;
using System.Text.Json;
using Engine.Core;
using Relay;

internal static class PilotObserve
{
    private static Move Read(int x, int y, bool dash)
    {
        using var file = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
            new[] { new { ticks = 1, input = new { x, y, dash } } }));
        return Replay<Move>.Read(file).Inputs.Single().Input;
    }

    public static void Main(string[] args)
    {
        var failed = new HashSet<string>();
        var hashes = new List<string>();
        foreach (var path in args.Skip(1))
        {
            var original = RelayGame.Load(args[0]);
            foreach (var part in Replay<Move>.Read(path).Inputs)
                for (int i = 0; i < part.Ticks; i++)
                {
                    original.Step(part.Input);
                    hashes.Add(original.StateHash());
                }
        }

        var game = RelayGame.Load(args[0]);
        void Step(int x, int y, bool dash, int pixels, string label)
        {
            var start = game.Ship.Position;
            var unit = x == 0 && y == 0 ? Vector2.Zero : Vector2.Normalize(new Vector2(x, y));
            game.Step(Read(x, y, dash));
            if (Vector2.Distance(start + pixels * unit, game.Ship.Position) > .001f)
                failed.Add(label);
        }

        try
        {
            Step(1, 0, true, 12, "speed");
            var save = game.SaveSnapshot();
            Step(0, -1, true, 4, "held");
            Step(1, 1, false, 4, "normal");
            game.RestoreSnapshot(save);
            Step(1, -1, true, 4, "held");
            Step(0, 0, false, 0, "normal");
            Step(-1, 1, true, 12, "speed");
            Step(0, 1, false, 4, "normal");
            Step(0, 0, true, 0, "stationary");
            Step(0, 1, true, 4, "held");
        }
        catch (InvalidDataException) { failed.Add("dash"); }
        Console.WriteLine(JsonSerializer.Serialize(new { failed, hashes }));
    }
}
