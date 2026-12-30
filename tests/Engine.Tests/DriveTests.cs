using System.Text.Json.Nodes;
using Engine.Cli;
using Starter;

namespace Engine.Tests;

public sealed class DriveTests : IDisposable
{
    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    public void Dispose() => dir.Delete(true);

    GameCli<Demo, Input> Game() => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter/level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        LoadSceneText = (text, _) => new(text),
        Window = new("sdl", (_, _, _) => throw new Exception("Unexpected window")),
        Inspect = (game, id) => game.Snapshot(id)
    };

    [Fact]
    public void DescribeIncludesDriveAndPortableControlNames()
    {
        using var output = new StringWriter();
        Assert.Equal(0, Game().Run(["describe"], output, TextWriter.Null));
        var info = JsonNode.Parse(output.ToString())!;
        Assert.Contains("--drive", info["commands"]!["play"]!.ToJsonString());
        Assert.Contains("Pad.LeftX", info["drive"]!.ToJsonString());
        Assert.Contains("Pad.A", info["drive"]!.ToJsonString());
        Assert.Contains("PlaySession.Resumed", info["drive"]!.ToJsonString());
    }

    [Theory]
    [InlineData("""{"ticks":1,"down":["Fire"]}""", "down")]
    [InlineData("""{"ticks":1,"up":["Pad.No"]}""", "up")]
    [InlineData("""{"ticks":-1}""", "ticks")]
    [InlineData("""{"ticks":1000000}""", "ticks")]
    [InlineData("""{"ticks":1,"unmapped":true}""", "unmapped")]
    [InlineData("""{"ticks":1,"text":123}""", "text")]
    [InlineData("""{"ticks":1,"sticks":{"Pad.LeftY":2}}""", "sticks")]
    [InlineData("""{"ticks":1,"pointer":{"x":10}}""", "y")]
    [InlineData("""{"ticks":1,"resize":{"width":0,"height":300}}""", "width")]
    [InlineData("""{"ticks":1,"resize":{"height":300}}""", "width")]
    [InlineData("""{"ticks":1,"pointer":{"x":1,"y":2,"button":null}}""", "button")]
    [InlineData("""{"ticks":1,"down":[null]}""", "down")]
    [InlineData("""{"ticks":1,"expect":{}}""", "expect")]
    [InlineData("""{"down":["A"]}""", "ticks")]
    public void ValidateEveryStepBeforeOpeningWindowOrRecording(string invalid, string field)
    {
        string path = Path.Combine(dir.FullName, "actions.json");
        string recording = Path.Combine(dir.FullName, "out.json");
        File.WriteAllText(path, """{"format":1,"steps":[{"ticks":2},""" + invalid + "]}");
        using var error = new StringWriter();
        Assert.Equal(2, Game().Run(["play", "--drive", path, "--record", recording], TextWriter.Null, error));
        Assert.False(File.Exists(recording));
        string message = JsonNode.Parse(error.ToString())!["error"]!.ToString();
        Assert.Contains("step 2", message);
        Assert.Contains(field, message);
    }

    [Fact]
    public void CannotWatchWhileDriving()
    {
        using var error = new StringWriter();
        var cli = Game();
        Assert.Equal(2, cli.Run(["play", "--scene", cli.DefaultScene, "--watch", "true", "--drive", "unused"],
            TextWriter.Null, error));
        Assert.Contains("--watch", error.ToString());
        Assert.Contains("--drive", error.ToString());
    }
}
