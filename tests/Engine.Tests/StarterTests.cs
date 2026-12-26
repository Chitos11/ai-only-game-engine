using System.Text.Json.Nodes;
using Engine.Core;
using Starter;

namespace Engine.Tests;

public class StarterTests : IDisposable
{
    private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    public void Dispose() => dir.Delete(true);
    private static string Scene => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter", "level.json"));

    [Fact]
    public void ListValidatesAllScenesAndSelectsAnIndependentStartingPoint()
    {
        string list = Path.Combine(dir.FullName, "list.json");
        string second = Path.Combine(dir.FullName, "b.json");
        File.WriteAllText(Path.Combine(dir.FullName, "a.json"), Scene);
        File.WriteAllText(second, Scene.Replace("\"x\": 0", "\"x\": 17"));
        File.WriteAllText(list, """{"format":1,"start":"one","scenes":{"one":"a.json","two":"b.json"}}""");
        var cli = new Engine.Cli.GameCli<Demo, Input>
        {
            DefaultScene = list,
            Load = path => new(File.ReadAllText(path)),
            LoadSceneText = (json, _) => new(json),
            Inspect = (game, id) => game.Snapshot(id)
        };
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        Assert.Equal(0, cli.Run(["run", "--start-scene", "two"], stdout, stderr));
        var row = JsonNode.Parse(stdout.ToString())!;
        Assert.Equal("two", (string?)row["scene"]);
        Assert.Equal(17, (int)row["state"]!["x"]!);
        File.WriteAllText(second, """{"format":1,"resources":{},"entities":[]}""");
        Assert.Equal(2, cli.Run(["validate"], new StringWriter(), stderr));
        var error = JsonNode.Parse(stderr.ToString())!["errors"]![0]!;
        Assert.Equal("two", (string?)error["scene"]);
        Assert.StartsWith("$.", (string?)error["path"]);
    }

    [Fact]
    public void StarterRestoresItsPositionAndGoalAndRestartsFromTheOriginalScene()
    {
        var scene = JsonNode.Parse(Scene)!;
        scene["entities"]![0]!["components"]!["starter.position"]!["x"] = 10;
        scene["resources"]!["starter.rules"]!["goal"] = 75;
        var game = new Demo(scene.ToJsonString());
        var copy = new Demo(Scene);
        for (int i = 0; i < 30; i++) game.Step(new(true));
        copy.RestoreSnapshot(game.SaveSnapshot());
        Assert.Equal(40, copy.X);
        Assert.Equal(75, copy.Goal);
        Assert.Equal(game.StateHash(), copy.StateHash());
        for (int i = 0; i < 35; i++)
        {
            copy.Step(new(true));
            game.Step(new(true));
            Assert.Equal(game.StateHash(), copy.StateHash());
        }
        Assert.True(copy.Finished);
        Assert.Equal(10, game.Restart().X);
        Assert.Equal(0, copy.Restart().X);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(500)]
    public void StarterAcceptsTheGoalBounds(int goal)
    {
        var scene = JsonNode.Parse(Scene)!;
        scene["resources"]!["starter.rules"]!["goal"] = goal;
        Assert.Equal(goal, new Demo(scene.ToJsonString()).Goal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(501)]
    public void StarterReportsInvalidGoals(int goal)
    {
        var scene = JsonNode.Parse(Scene)!;
        scene["resources"]!["starter.rules"]!["goal"] = goal;
        var error = Assert.Single(Assert.Throws<SceneLoadException>(() => new Demo(scene.ToJsonString())).Errors);
        Assert.Equal("$.resources['starter.rules'].goal", error.Path);
    }
}
