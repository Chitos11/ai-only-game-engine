using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Starter;

namespace Engine.Tests;

public sealed class RenderTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    string Image => Path.Combine(folder, "test.png");
    string Scene => Path.Combine(AppContext.BaseDirectory, "starter", "level.json");
    public void Dispose() => Directory.Delete(folder, true);

    GameCli<Demo, Input> Game(bool mutate = false, bool fail = false) => new()
    {
        DefaultScene = Scene,
        Load = file => new Demo(File.ReadAllText(file)),
        LoadWithSeed = (file, seed) =>
        {
            var game = new Demo(File.ReadAllText(file));
            RandomStreams.Register(game.Components);
            game.World.AddResource(new RandomStreams(seed));
            return game;
        },
        Inspect = (g, _) => new { g.X, seed = g.World.GetResource<RandomStreams>().Seed },
        DrawFrame = (g, f) => { f.Begin(32, 16); if (mutate) g.Step(new(true)); },
        Render = new(typeof(string), (_, w, h, output) =>
        {
            output.WriteByte(42);
            if (fail) throw new InvalidDataException("Failed after first byte");
            return new("test", "card");
        })
    };

    static JsonObject Call(GameCli<Demo, Input> cli, int expected, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = cli.Run(args, stdout, stderr);
        Assert.True(code == expected, $"{code}: {stdout}{stderr}");
        return JsonNode.Parse((code == 0 ? stdout : stderr).ToString())!.AsObject();
    }

    [Fact]
    public void RenderUsesRunStateAtSeedAndRejectsDrawingMutations()
    {
        string[] args = ["--scene", Scene, "--ticks", "9", "--seed", "123"];
        var run = Call(Game(), 0, ["run", .. args]);
        var image = Call(Game(), 0, ["render", .. args, "--out", Image]);
        Assert.True(JsonNode.DeepEquals(run["state"], image["state"]));
        Assert.Equal(123, (long)image["state"]!["seed"]!);
        Assert.Equal(9, (long)image["tick"]!);
        Assert.True((bool)image["hashChecked"]!);
        Assert.Equal(32, (int)image["width"]!);
        Assert.Equal(16, (int)image["height"]!);
        Call(Game(), 2, "render", "--out", Image);
        Assert.Equal(new byte[] { 42 }, File.ReadAllBytes(Image));
        File.Delete(Image);
        var failure = Call(Game(mutate: true), 3, "render", "--out", Image);
        Assert.Contains("changed", (string)failure["error"]!);
        Assert.Empty(Directory.GetFileSystemEntries(folder));
    }

    [Fact]
    public void RenderIsAtomicAndHonorsSceneMismatch()
    {
        var path = Path.Combine(folder, "tape.json");
        var cli = Game();
        var game = cli.LoadWithSeed!(Scene, 42);
        var header = ReplayMetadata.Capture(game, SceneHash.Compute("different"u8.ToArray()));
        using (var stream = File.Create(path)) new Replay<Input>([new(3, new(true))], header).Write(stream);
        Call(cli, 2, "render", "--out", Image, "--replay", path);
        Call(cli, 2, "render", "--out", Image, "--scene-mismatch", "allow");
        Call(Game(fail: true), 2, "render", "--out", Image);
        Assert.Single(Directory.GetFileSystemEntries(folder));
        var result = Call(cli, 0, "render", "--replay", path, "--scene-mismatch", "allow", "--out", Image);
        Assert.Single(result["warnings"]!.AsArray());
        Assert.Equal(3, (int)result["state"]!["x"]!);
    }
}
