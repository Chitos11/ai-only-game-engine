using System.Text.Json;
using Engine.Core;

static object[] Frame(Trip game) => [game.Cell, game.Tick, game.Finished, game.Distance];

var route = Replay<int>.Read("delivery.json").Inputs
    .SelectMany(part => Enumerable.Repeat(part.Input, part.Ticks)).ToArray();
var game = new Trip();
var frames = new List<object[]> { Frame(game) };
var restored = new List<object[]>();
var continued = new List<object[]>();
foreach (var move in route.Append(-1))
{
    game.Step(move);
    frames.Add(Frame(game));
}
for (int tick = 0; tick <= route.Length; tick++)
{
    var original = new Trip();
    foreach (int move in route.Take(tick)) original.Step(move);
    var save = original.SaveSnapshot();
    original.Step(1);
    foreach (var copy in new[] { original, new Trip() })
    {
        copy.RestoreSnapshot(save);
        restored.Add(Frame(copy));
        foreach (int move in new[] { -1, 0, 1, 1 }) copy.Step(move);
        continued.Add(Frame(copy));
    }
}
Console.WriteLine(JsonSerializer.Serialize(new { frames, restored, continued }));
