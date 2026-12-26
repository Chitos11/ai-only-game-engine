using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Starter;

namespace Engine.Tests;

public sealed class AssetQueryTests : IDisposable
{
    readonly DirectoryInfo folder = Directory.CreateTempSubdirectory();
    public void Dispose() => folder.Delete(true);
    string PathOf(string name) => Path.Combine(folder.FullName, name);
    string Write(string name, string text)
    {
        File.WriteAllText(PathOf(name), text);
        return PathOf(name);
    }

    public AssetQueryTests()
    {
        Write("level.json", File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter", "level.json")));
        File.WriteAllBytes(PathOf("tile.png"), PngFixture.Image(PngFixture.Header(2), [0,1,2,3,4,5,6,7,8]));
        Write("images.json", """{"format":1,"images":{"tile":{"file":"tile.png"}}}""");
    }

    GameCli<Demo, Input> Game() => new()
    {
        DefaultScene = PathOf("level.json"), Images = new(PathOf("images.json")),
        Load = file => new(File.ReadAllText(file)), LoadSceneText = (text, _) => new(text),
        Inspect = (g, id) => g.Snapshot(id), RegisterComponents = Demo.RegisterComponents,
        DrawFrame = (_, frame) => frame.Begin(10, 10)
    };

    static JsonNode Call(GameCli<Demo, Input> cli, int code, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int status = cli.Run(args, output, error);
        Assert.True(status == code, $"Expected {code}, got {status}: {error}");
        var raw = (code == 2 ? error : output).ToString();
        if (args[0] == "assets" && code != 2) Assert.EndsWith("}\n", raw);
        return JsonNode.Parse(raw)!;
    }

    [Fact]
    public void StateQueriesNeverOpenTheImageManifest()
    {
        File.Delete(PathOf("images.json"));
        var cli = Game();
        Call(cli, 0, "run", "--ticks", "1");
        Call(cli, 0, "verify", "--checks", Write("check.json", """[{"tick":1,"expect":{"x":0}}]"""));
        var frame = Call(cli, 2, "verify", "--checks", Write("frame.json",
            """[{"tick":0,"frame":[{"name":"tile","visible":true}]}]"""));
        Assert.Contains("image error", (string?)frame["error"], StringComparison.OrdinalIgnoreCase);
        Call(cli, 2, "validate");
        Call(cli, 2, "assets");
    }

    [Fact]
    public void InventoryPagesAreStableAndBrokenEntriesDoNotHideTheRest()
    {
        var sheets = Enumerable.Range(0, 250).Reverse().ToDictionary(i => $"t{i:D3}", _ => new { file = "tile.png" });
        Write("images.json", JsonSerializer.Serialize(new { format = 1, images = sheets }));
        var cli = Game();
        var all = Call(cli, 0, "assets", "--kind", "image", "--limit", "250")["assets"]!.AsArray();
        Assert.Equal(250, all.Count);
        var rows = new JsonArray();
        string[] flags = ["--kind", "image"];
        do
        {
            var page = Call(cli, 0, ["assets", ..flags]);
            Assert.Equal(250, (int)page["total"]!);
            Assert.InRange(page["assets"]!.AsArray().Count, 1, 100);
            foreach (var row in page["assets"]!.AsArray()) rows.Add(row!.DeepClone());
            flags = ((string?)page["next"])?.Split(' ') ?? [];
        } while (flags.Length != 0);
        Assert.True(JsonNode.DeepEquals(rows, all));
        Assert.Equal("t000", (string?)rows[0]!["name"]);
        Write("images.json", """{"format":1,"images":{"bad":{"file":"bad.png"},"valid":{"file":"tile.png"}}}""");
        Write("bad.png", "bad");
        File.Copy(PathOf("tile.png"), PathOf("spare.png"));
        Directory.CreateDirectory(PathOf("loose"));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"), PathOf("loose/hit.wav"));
        var bad = Call(cli, 1, "assets", "--unused", "true")["assets"]!.AsArray();
        Assert.Contains(bad, x => (string?)x!["name"] == "bad" && x["error"] != null && (int)x["bytes"]! == 3);
        Assert.Contains(bad, x => (string?)x!["name"] == "valid" && x["error"] == null);
        Assert.Contains(bad, x => (string?)x!["file"] == "spare.png" && !(bool)x["listed"]!);
        Assert.Contains(bad, x => (string?)x!["file"] == "loose/hit.wav" && !(bool)x["listed"]!);
        Assert.DoesNotContain(folder.FullName, bad.ToJsonString());
        Write("images.json", "{");
        Call(cli, 2, "assets");
    }

    [Fact]
    public void InventoryUsesRawBytesForDiskHashAndNormalizedJsonForSceneHash()
    {
        var cli = Game();
        var path = PathOf("level.json");
        string source = File.ReadAllText(path).ReplaceLineEndings("\n");
        var rows = new List<JsonNode>();
        foreach (var end in new[] { "\n", "\r\n" })
        {
            var bytes = Encoding.UTF8.GetBytes(source.ReplaceLineEndings(end));
            File.WriteAllBytes(path, bytes);
            var row = Assert.Single(Call(cli, 0, "assets", "--kind", "scene")["assets"]!.AsArray())!;
            Assert.Equal(bytes.Length, (int)row["bytes"]!);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), (string?)row["sha256"]);
            Assert.Equal((string?)Call(cli, 0, "validate")["sceneHash"], (string?)row["sceneHash"]);
            rows.Add(row);
        }
        Assert.NotEqual((int)rows[0]["bytes"]!, (int)rows[1]["bytes"]!);
        Assert.NotEqual((string?)rows[0]["sha256"], (string?)rows[1]["sha256"]);
        Assert.Equal((string?)rows[0]["sceneHash"], (string?)rows[1]["sceneHash"]);
    }
}
