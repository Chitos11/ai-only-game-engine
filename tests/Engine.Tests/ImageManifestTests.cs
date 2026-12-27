using System.Drawing;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Rendering;
using Starter;

namespace Engine.Tests;

public sealed class ImageManifestTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory().FullName;
    private string FileName(string name) => Path.Combine(folder, name);
    private string Manifest => FileName("images.json");

    public ImageManifestTests()
    {
        File.WriteAllBytes(FileName("tile.png"), PngFixture.Image(PngFixture.Header(2), [0,1,2,3,4,5,6,7,8]));
        File.WriteAllText(Manifest, """
            {"format":1,"images":{
              "hero":{"file":"tile.png","regions":{"idle":{"x":1,"y":0,"width":1,"height":1}}},
              "back":{"file":"tile.png"}}}
            """);
    }

    public void Dispose() => Directory.Delete(folder, true);

    private GameCli<Demo, Input> Game(string name = "hero/idle", RectangleF? source = null, long start = 0,
        Action<Demo>? play = null, string? level = null) => new()
    {
        DefaultScene = level ?? Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        Inspect = (g, id) => g.Snapshot(id),
        Images = new(Manifest),
        DrawFrame = (game, frame) =>
        {
            frame.Begin(32, 32);
            frame.Rectangle(new(0, 0, 32, 32), Color.White);
            using var group = frame.Group(entity: "player");
            if (game.Tick < start) return;
            RectangleF dest = new(0, 0, 32, 32);
            if (source.HasValue) frame.Sprite(name, source.Value, dest);
            else frame.SpriteRegion(name, dest, flipX: true);
        },
        Render = new(typeof(string), (_, _, _, _) => throw new Exception("Opened GPU")),
        Play = (game, _) =>
        {
            if (play == null) throw new Exception("Opened window");
            play(game);
        },
        Capture = (_, _) => throw new Exception("Opened capture")
    };

    private static JsonNode Call(GameCli<Demo, Input> cli, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = cli.Run(args, output, error);
        Assert.True(code == expected, $"code {code} {output}{error}");
        Assert.Empty((code == 0 ? error : output).ToString());
        string raw = (code == 0 ? output : error).ToString();
        Assert.Single(raw.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        return JsonNode.Parse(raw)!;
    }

    [Fact]
    public void DataUsesSourceArtAndSceneAcrossCommandsWithoutChangingTheNextRun()
    {
        File.Copy(Game().DefaultScene, FileName("level.json"));
        var cli = Game("new/idle", level: FileName("level.json"));
        string data = Directory.CreateDirectory(FileName("source art")).FullName;
        string scene = Path.Combine(data, "level.json");
        File.WriteAllText(scene, File.ReadAllText(cli.DefaultScene).Replace("120", "71"));
        File.Copy(FileName("tile.png"), Path.Combine(data, "tile.png"));
        File.WriteAllText(Path.Combine(data, "images.json"), File.ReadAllText(Manifest).Replace("hero", "new"));
        var checks = FileName("art.json");
        File.WriteAllText(checks, """
            [{"tick":0,"expect":{"goal":71},"frame":[{"entity":"player","visible":true}]}]
            """);
        Assert.Equal("hero", (string?)Call(cli, 0, "images")["images"]![0]!["name"]);
        foreach (string verb in new[] { "--help", "describe" })
            foreach (string command in new[] { "validate", "assets", "images", "frame", "verify", "play", "capture" })
                Assert.Contains("--data", Call(cli, 0, verb)["commands"]![command]!.ToString());
        Assert.Equal("new", (string?)Call(cli, 0, "images", "--data", data)["images"]![0]!["name"]);
        Assert.Equal(2, (int)Call(cli, 0, "validate", "--data", data)["images"]!);
        Assert.Equal(1, (int)Call(cli, 0, "assets", "--name", "new", "--data", data)["assets"]!.AsArray().Count);
        Call(cli, 0, "frame", "--data", data);
        Call(cli, 0, "verify", "--data", data, "--checks", checks);
        Assert.Equal(120, (int)Call(cli, 0, "run", "--data", data, "--scene", cli.DefaultScene)["state"]!["goal"]!);
        File.Delete(scene);
        Call(cli, 2, "validate", "--data", data);
        Call(cli, 0, "validate", "--data", data, "--scene", cli.DefaultScene);
        File.Delete(Path.Combine(data, "images.json"));
        Call(cli, 2, "images", "--data", data);
        Call(cli, 2, "run", "--data", FileName("missing"), "--scene", cli.DefaultScene);
        Assert.Equal("hero", (string?)Call(cli, 0, "images")["images"]![0]!["name"]);
    }

    [Fact]
    public void QueryReportsHashRegionsPagesAndResolvedCoordinates()
    {
        var cli = Game();
        Assert.Equal(2, (int)Call(cli, 0, "validate")["images"]!);
        Assert.NotNull(Call(cli, 0, "describe")["images"]!["properties"]!["images"]);
        var result = Call(cli, 0, "images", "--limit", "1");
        Assert.Equal("--from 1 --limit 1", (string?)result["next"]);
        var row = Assert.Single(result["images"]!.AsArray())!;
        Assert.Equal("hero", (string?)row["name"]);
        Assert.Equal("tile.png", (string?)row["file"]);
        Assert.Equal(2, (int)row["width"]!);
        Assert.Equal(1, (int)row["height"]!);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(FileName("tile.png")))), (string?)row["sha256"]);
        Assert.Equal("back", (string?)Call(cli, 0, "images", "--from", "1")["images"]![0]!["name"]);
        Assert.Equal("back", (string?)Call(cli, 0, "images", "--name", "back")["images"]![0]!["name"]);
        Call(cli, 2, "images", "--limit", "0");
        Call(cli, 2, "images", "--name", "absent");
        var command = Call(cli, 0, "frame", "--detail", "true")["commands"]![1]!;
        Assert.True(JsonNode.DeepEquals(row["regions"]!["idle"], command["source"]));
        Assert.Equal("hero", (string?)command["image"]);
        Assert.Equal(2, (int)Call(Game("hero"), 0, "frame", "--detail", "true")["commands"]![1]!["source"]!["width"]!);
        Call(Game("hero", new(1, 0, 1, 1)), 0, "frame");
    }

    [Fact]
    public void AllManifestAndFileErrorsIdentifyTheField()
    {
        File.WriteAllBytes(FileName("bad.png"), [1, 2, 3]);
        File.WriteAllText(Manifest, """
            {"format":2,"junk":1,"images":{
              "a/b":{"file":"missing.png"},
              "bad":{"file":"bad.png"},
              "hero":{"file":"tile.png","regions":{
                "idle":{"x":1,"y":0,"width":2,"height":0},
                "a/b":{"x":-1,"y":2,"width":1,"height":1}}},
              "case":{"file":"Tile.png"},"escape":{"file":"../tile.png"},
              "dupe":{"file":"tile.png","file":"tile.png"}}}
            """);
        var errors = Call(Game(), 2, "validate")["errors"]!.AsArray();
        string[] expected =
        [
            "$.format", "$.junk", "$.images['a/b']", "$.images['a/b'].file", "$.images['bad'].file",
            "$.images['hero'].regions['idle'].width", "$.images['hero'].regions['idle'].height",
            "$.images['hero'].regions['a/b']", "$.images['hero'].regions['a/b'].x", "$.images['hero'].regions['a/b'].y",
            "$.images['case'].file", "$.images['escape'].file", "$.images['dupe'].file"
        ];
        Assert.Equal(expected.Order(), errors.Select(e => (string)e!["path"]!).Order());
        Assert.All(errors, e => Assert.False(string.IsNullOrWhiteSpace((string?)e!["message"])));
        Assert.NotNull(errors.Single(e => (string?)e!["path"] == "$.junk")!["allowed"]);
        File.WriteAllText(Manifest, """{"format":1,"images":{""" +
            string.Join(",", Enumerable.Range(0, 32).Select(i => $"\"key{i}\":{{}}")) + "}}");
        var many = Call(Game(), 2, "images");
        Assert.Equal(32, (int)many["errorCount"]!);
        Assert.Equal(20, many["errors"]!.AsArray().Count);
    }

    [Fact]
    public void RejectsLinksAndCaseChangesInsideSubdirectories()
    {
        Directory.CreateDirectory(FileName("art"));
        File.Copy(FileName("tile.png"), FileName("art/tile.png"));
        if (!OperatingSystem.IsWindows()) File.CreateSymbolicLink(FileName("art/link.png"), FileName("tile.png"));
        foreach (string path in new[] { "art/link.png", "Art/tile.png", "art/Tile.png", "/tile.png", "C:/tile.png" })
        {
            File.WriteAllText(Manifest, """{"format":1,"images":{"tile":{"file":"PATH"}}}""".Replace("PATH", path));
            Assert.Equal("$.images['tile'].file", (string?)Call(Game(), 2, "validate")["errors"]![0]!["path"]);
        }
    }

    [Theory]
    [InlineData("missing", false)]
    [InlineData("hero/missing", false)]
    [InlineData("hero", true)]
    public void InvalidSpritesFailBeforeOpeningOutputOrWindow(string name, bool outside)
    {
        var game = Game(name, outside ? new RectangleF(1, 0, 2, 1) : null);
        var path = FileName("absent/test.png");
        foreach (string[] args in new string[][] { ["frame"], ["play"], ["render","--out",path], ["capture","--out",path] })
        {
            var failure = Call(game, 3, args);
            Assert.Equal(0, (int)failure["tick"]!);
            Assert.Equal("player", (string?)failure["entity"]);
            Assert.Equal(1, (int)failure["index"]!);
            Assert.Equal(name, (string?)failure["image"]);
            Assert.Contains("hero", failure["allowed"]!.ToJsonString());
            Assert.False(Directory.Exists(FileName("absent")));
        }
    }

    [Fact]
    public void ReportsFirstBadDrawAtItsOwnTick()
    {
        var game = Game("absent", start: 4);
        Call(game, 0, "frame", "--ticks", "3");
        var result = Call(game, 3, "render", "--ticks", "4", "--out", FileName("test.png"));
        Assert.Equal(4, (int)result["tick"]!);
        Assert.Equal("absent", (string?)result["image"]);
    }

    [Fact]
    public void RestartedDesktopSessionReportsItsCurrentDrawTick()
    {
        var game = Game(play: initial =>
        {
            var restarted = initial.Restart();
            restarted.Step(new Input(true));
            var frame = new Frame2D { Images = new ImageProfile(Manifest).Load() };
            frame.Begin(32, 32);
            try { frame.SpriteRegion("hero/missing", new(1, 1, 16, 16)); }
            catch (SpriteImageException e) { e.Tick = restarted.Tick; throw; }
        });
        var result = Call(game, 3, "play");
        Assert.Equal(1, (int)result["tick"]!);
        Assert.Equal("play", (string?)result["phase"]);
    }

    [Fact]
    public void ReusesLoadedPixelsAfterRestart()
    {
        var profile = new ImageProfile(Manifest);
        var sheets = profile.Load();
        File.Delete(FileName("tile.png"));
        Assert.Same(sheets, profile.Load());
        var frame = new Frame2D { Images = sheets };
        for (int i = 0; i < 2; i++)
        {
            frame.Begin(32, 32);
            frame.SpriteRegion("hero/idle", new(1, 2, 3, 4));
            frame.End();
            Assert.Equal(new RectangleF(1, 0, 1, 1), frame[0].Source);
        }
    }
}
