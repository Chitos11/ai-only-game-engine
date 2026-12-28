// Compiled into the guide project only. Read the same list, inputs and CLI trace as the game.
using System.Text.Json;
using Engine.Core;

internal static class TimingProbe
{
    public static int Main(string[] args) => args is ["check-saves", var data, var trace]
        ? Check(data, trace) : Program.Main(args);

    private static int Check(string data, string trace)
    {
        string Read(string name) => File.ReadAllText(Path.Combine(data, name));
        var rooms = SceneList.Parse(Read("list.json"), Read)!;
        Patrol NewGame() => Simulation<Buttons>.FromScenes(rooms, json => new Patrol(json));
        var inputs = Replay<Buttons>.Read(Path.Combine(data, "round.json")).Inputs
            .SelectMany(segment => Enumerable.Repeat(segment.Input, segment.Ticks)).ToArray();
        var hashes = File.ReadLines(trace).Skip(1).SkipLast(1)
            .Select(row => JsonSerializer.Deserialize<JsonElement>(row).GetProperty("hash").GetString()).ToArray();
        if (hashes.Length != inputs.Length + 1) throw new Exception("Incomplete trace");

        var original = NewGame();
        for (int tick = 0; tick <= inputs.Length; tick++)
        {
            if (original.StateHash() != hashes[tick]) throw new Exception($"Replay at {tick}");
            // Mid-tween, preparation, pause, attack, hit and the next room.
            if (tick is 5 or 13 or 16 or 22 or 26 or 32 or 43)
            {
                var copy = NewGame();
                copy.RestoreSnapshot(original.SaveSnapshot());
                for (int i = tick; i <= inputs.Length; i++)
                {
                    if (copy.StateHash() != hashes[i]) throw new Exception($"Restored at {tick}, diverged at {i}");
                    if (i < inputs.Length) copy.Step(inputs[i]);
                }
            }
            if (tick < inputs.Length) original.Step(inputs[tick]);
        }
        Console.WriteLine("{\"ok\":true}");
        return 0;
    }
}
