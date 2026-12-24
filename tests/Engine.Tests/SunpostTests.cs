using Engine.Core;
using Sunpost;

namespace Engine.Tests;

public class SunpostTests
{
    private static string Data(string file) => Path.Combine(AppContext.BaseDirectory, "sunpost", file);
    private static Route Level => GameJson.Read<Route>(Data("level.json"));

    [Theory]
    [InlineData("win.json", Delivery.Delivered)]
    [InlineData("fall.json", Delivery.Fell)]
    public void RouteCanBeWonAndLostWithThePublishedInputs(string file, Delivery result)
    {
        var game = new CourierGame(Level);
        foreach (var segment in GameJson.Read<Segment<Control>[]>(Data(file)))
            for (int i = 0; i < segment.Ticks; i++) game.Step(segment.Input);
        Assert.Equal(result, game.Status);
        if (result == Delivery.Delivered)
        {
            Assert.Equal(8, game.Taken);
            Assert.True(game.Camera.Center.X > 700);
        }
    }

    [Fact]
    public void SaveRestoresPhysicsAndInputsWithoutUsingWindowTime()
    {
        var game = new CourierGame(Level);
        var history = new Recording<Control>();
        for (int i = 0; i < 85; i++)
        {
            var input = new Control(1, i == 70);
            history.Append(input);
            game.Step(input);
        }
        var file = Path.GetTempFileName();
        try
        {
            var slot = new SaveSlot<Journey>(file, 1);
            slot.Write(game.Save(history));
            var restored = CourierGame.Resume(Level, slot.Read(), out var replay);
            Assert.Equal(history.Ticks, replay.Ticks);
            Assert.Equal(GameJson.Write(game.Snapshot(null)), GameJson.Write(restored.Snapshot(null)));
            for (int i = 0; i < 20; i++)
            {
                restored.Step(new(1, false));
                game.Step(new(1, false));
            }
            Assert.Equal(GameJson.Write(game.Snapshot(null)), GameJson.Write(restored.Snapshot(null)));
            Assert.Throws<InvalidDataException>(() => CourierGame.Resume(Level with { TimeLimit = 60 }, slot.Read(), out _));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void InvalidMapsAndAxesAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => new CourierGame(Level with { Rows = ["P#F", "#.."] }));
        Assert.Throws<InvalidDataException>(() => new CourierGame(Level with { Rows = ["P#F", "*..", "##z"] }));
        Assert.Throws<InvalidDataException>(() => new Control(3, false));
    }
}
