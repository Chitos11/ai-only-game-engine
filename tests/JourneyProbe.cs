// Built inside a disposable generated SUNPOST project, separate from the transferred files.
using Engine.Core;
using Sunpost;
using Input = Sunpost.Control;

internal static class JourneyProbe
{
    static void Main(string[] args)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "data");
        var game = CourierGame.Load(Path.Combine(data, "level.json"));
        var inputs = Replay<Input>.Read(Path.Combine(data, "win.json")).Inputs
            .SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray();
        var tape = new Recording<Input>();
        foreach (var input in inputs.Take(205))
        {
            tape.Append(input);
            game.Step(input);
        }
        var slot = new SaveSlot<Journey>(args[0], Journey.Version);
        if (args[1] == "write") slot.Write(game.Save(tape));
        var resumed = CourierGame.Resume(game.SceneJson, slot.Read(), out var loaded);
        if (resumed.Tick != 205 || resumed.StateHash() != game.StateHash() || !loaded.Segments.SequenceEqual(tape.Segments))
            throw new InvalidDataException("Journey or recording changed during transfer.");
        foreach (var input in inputs.Skip(205))
        {
            if (game.Finished) break;
            game.Step(input);
            resumed.Step(input);
            loaded.Append(input);
            if (game.StateHash() != resumed.StateHash()) throw new InvalidDataException("Resumed game diverged.");
        }
        if (!resumed.Finished || loaded.Ticks != resumed.Tick) throw new InvalidDataException("Incomplete journey.");
        Console.WriteLine($"SUNPOST save at 205 resumed to {resumed.Tick} {resumed.StateHash()}");
    }
}
