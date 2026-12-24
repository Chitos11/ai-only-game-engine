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
            string slot = $"voyage-{frames.Count}.json";
            foreach (char move in moves)
            {
                if (move == 'S')
                {
                    game.WriteSlot(slot);
                    continue;
                }
                if (move is 'N' or 'O')
                {
                    game = new Demo(scene);
                    game.ReadSlot(move == 'O' ? "data/legacy.json" : slot);
                    continue;
                }
                game.Step(new Input(Right: move is 'R' or 'E' or 'B', Left: move is 'L' or 'Q' or 'B',
                                    Up: move is 'U' or 'Q' or 'E', Down: move == 'D'));
            }
            frames.Add(new object[] { game.Player.X, game.Player.Y, game.Enemy.X, game.Enemy.Y,
                                      game.A.X, game.B.X, game.Score, game.Key, game.Won, game.Lost });
        }
        Console.WriteLine(JsonSerializer.Serialize(frames));
    }
}
