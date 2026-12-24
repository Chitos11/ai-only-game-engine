using Engine.Core;
using Skyway;

namespace Engine.Tests;

public sealed class SkywayTests
{
    private static string Data(string file) => Path.Combine(AppContext.BaseDirectory, "skyway", file);
    private static Course Level => GameJson.Read<Course>(Data("level.json"));

    [Theory]
    [InlineData("win.json", Flight.Won)]
    [InlineData("fall.json", Flight.Fell)]
    public void ReplayReachesExpectedOutcomeAndCanBeInspected(string file, Flight status)
    {
        var game = new SkyGame(Level);
        var twin = new SkyGame(Level);
        foreach (var part in GameJson.Read<Segment<Drive>[]>(Data(file)))
        {
            for (int i = 0; i < part.Ticks; i++)
            {
                game.Step(part.Input);
                twin.Step(part.Input);
            }
            Assert.Equal(GameJson.Write(game.Snapshot(null)), GameJson.Write(twin.Snapshot(null)));
        }
        Assert.Equal(status, game.Status);
        Assert.Contains("pilot", GameJson.Write(game.Snapshot("pilot")));
        if (status == Flight.Won)
        {
            Assert.Equal(3, game.Collected);
            Assert.True(game.Camera.Position.Z < -18);
        }
    }

    [Fact]
    public void PilotStopsAtBarrierCanSlideAlongItAndCannotWinWithoutCores()
    {
        var game = new SkyGame(Level);
        for (int i = 0; i < 200; i++) game.Step(new(0, -1));
        Assert.InRange(game.Player.Center.Z, -7.3f, -6.8f);
        Assert.Equal(.5f, game.Player.Center.Y);
        Assert.Equal(1, game.Collected);
        for (int i = 0; i < 25; i++) game.Step(new(-1, -1));
        // Normalized diagonal speed moves the pilot 1.77 units sideways in 25 ticks.
        Assert.InRange(game.Player.Center.X, -1.78f, -1.76f);
        Assert.Equal(-7.1f, game.Player.Center.Z, 3);
        for (int i = 0; i < 10; i++) game.Step(new(-1, -1));
        Assert.True(game.Player.Center.Z < -7.4f);
        var skip = new SkyGame(Level with { Walls = [] });
        for (int i = 0; i < 290; i++) skip.Step(new(0, -1));
        Assert.Equal(Flight.Running, skip.Status);
    }

    [Fact]
    public void RejectsInvalidAxesAndUnusableScenes()
    {
        Assert.Throws<InvalidDataException>(() => new Drive(0, -2));
        Assert.Throws<InvalidDataException>(() => new SkyGame(Level with { Cores = [] }));
        Assert.Throws<InvalidDataException>(() => new SkyGame(Level with { Cores = [new(0, -8)] }));
        Assert.Throws<InvalidDataException>(() => new SkyGame(Level with { Walls = [new(0, 0, 1)] }));
    }

    [Theory]
    [InlineData("""{"cores":[{"z":-5}],"walls":[]}""")]
    [InlineData("""{"cores":[{"x":0,"z":-5}],"walls":[{"width":1,"z":-12}]}""")]
    public void SceneCoordinatesMustBeExplicit(string json)
    {
        var file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, json);
            Assert.Throws<System.Text.Json.JsonException>(() => GameJson.Read<Course>(file));
        }
        finally { File.Delete(file); }
    }
}
