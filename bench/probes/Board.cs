using System.Text.Json;

var frames = new List<object>();
foreach (string moves in args)
{
    var game = new Runner();
    foreach (char move in moves)
        game.Step(move == 'L' ? -1 : move == 'R' ? 1 : 0);
    frames.Add(new object[] { game.Cell, game.Score, game.Won });
}
Console.WriteLine(JsonSerializer.Serialize(frames));
