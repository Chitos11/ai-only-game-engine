using System.Text.Json.Nodes;
using Engine.Core;
using Skyway;

namespace Engine.Tests;

public sealed class SkywayTests
{
    private static string Data(string file) => Path.Combine(AppContext.BaseDirectory, "skyway", file);
    private static string Scene => File.ReadAllText(Data("level.json"));

    [Theory]
    [InlineData("win.json", Flight.Won)]
    [InlineData("fall.json", Flight.Fell)]
    public void ReplayReachesExpectedOutcomeAndCanBeInspected(string file, Flight status)
    {
        var game = new SkyGame(Scene);
        var twin = new SkyGame(Scene);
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
    public void PilotStopsAtWallCanSlideAlongItAndCannotWinWithoutCores()
    {
        var game = new SkyGame(Scene);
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
        var open = JsonNode.Parse(Scene)!;
        var entities = open["entities"]!.AsArray();
        entities.RemoveAt(3);
        entities.RemoveAt(2);
        var skip = new SkyGame(open.ToJsonString());
        for (int i = 0; i < 290; i++) skip.Step(new(0, -1));
        Assert.Equal(Flight.Running, skip.Status);
    }

    [Fact]
    public void RejectsInvalidAxesAndUnusableScenes()
    {
        Assert.Throws<InvalidDataException>(() => new Drive(0, -2));
        var scene = JsonNode.Parse(Scene)!;
        var entities = scene["entities"]!.AsArray();
        var core = entities[4]!["components"]!["skyway.powercore"]!["position"]!;
        core["z"] = -8;
        Assert.Throws<SceneLoadException>(() => new SkyGame(scene.ToJsonString()));
        while (entities.Count > 4) entities.RemoveAt(4);
        Assert.Throws<SceneLoadException>(() => new SkyGame(scene.ToJsonString()));
        entities[2]!["components"]!["engine.box3d"]!["center"]!["z"] = 0;
        var error = Assert.Throws<SceneLoadException>(() => new SkyGame(scene.ToJsonString()));
        Assert.Contains(error.Errors, e => e.Entity == "wall-1" && e.Path.EndsWith(".center.z"));
    }

    [Theory]
    [InlineData(4, "skyway.powercore", "position")]
    [InlineData(2, "engine.box3d", "center")]
    public void SceneCoordinatesMustBeExplicit(int index, string component, string field)
    {
        var scene = JsonNode.Parse(Scene)!;
        var entity = scene["entities"]![index]!;
        entity["components"]![component]![field]!.AsObject().Remove("x");
        var error = Assert.Single(Assert.Throws<SceneLoadException>(() => new SkyGame(scene.ToJsonString())).Errors);
        Assert.Equal(entity["id"]!.GetValue<string>(), error.Entity);
        Assert.Equal($"$.entities[{index}].components['{component}'].{field}.x", error.Path);
    }
}
