using System.Text.Json;
using Engine.Core;
using Starter;

internal static class PilotObserve
{
    private static object[] Frame(Demo game) => [game.X, game.Tick, game.Finished, game.Distance];

    public static void Main()
    {
        string scene = File.ReadAllText("data/level.json");
        var route = Replay<Input>.Read("data/win.json").Inputs
            .SelectMany(part => Enumerable.Repeat(part.Input, part.Ticks)).ToArray();
        var game = new Demo(scene);
        var frames = new List<object[]> { Frame(game) };
        var restored = new List<object[]>();
        var continued = new List<object[]>();
        foreach (var move in route.Append(new Input(Left: true)))
        {
            game.Step(move);
            frames.Add(Frame(game));
        }
        for (int tick = 0; tick <= route.Length; tick++)
        {
            var original = new Demo(scene);
            foreach (var move in route.Take(tick)) original.Step(move);
            var save = original.SaveSnapshot();
            original.Step(new Input(Right: true));
            foreach (var copy in new[] { original, new Demo(scene) })
            {
                copy.RestoreSnapshot(save);
                restored.Add(Frame(copy));
                foreach (int move in new[] { -1, 0, 1, 1 }) copy.Step(new Input(move > 0, move < 0));
                continued.Add(Frame(copy));
            }
        }
        Console.WriteLine(JsonSerializer.Serialize(new { frames, restored, continued }));
    }
}
