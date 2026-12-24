using System.Text.Json;
using Starter;

internal static class PilotObserve
{
    public static void Main(string[] args)
    {
        var scene = File.ReadAllText("data/level.json");
        var frames = new List<object>();
        foreach (string moves in args)
        {
            var game = new Demo(scene);
            foreach (char move in moves)
                game.Step(new Input(Right: move == 'R', Left: move == 'L',
                                    Up: move == 'U', Down: move == 'D'));
            frames.Add(new object[] { game.Player.X, game.Player.Y, game.Enemy.X,
                                      game.Enemy.Y, game.Score, game.Lives, game.Won });
        }
        Console.WriteLine(JsonSerializer.Serialize(frames));
    }
}
