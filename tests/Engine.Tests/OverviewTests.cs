using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Starter;

namespace Engine.Tests;

public sealed class OverviewTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory().FullName;
    string Write(string name, string contents)
    {
        string path = Path.Combine(root, name);
        File.WriteAllText(path, contents);
        return path;
    }

    public void Dispose() => Directory.Delete(root, true);

    static JsonObject Read<TGame, TInput>(GameCli<TGame, TInput> cli, int code, params string[] args)
        where TGame : Simulation<TInput> where TInput : struct
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int actual = cli.Run(args, output, error);
        Assert.True(code == actual, $"{actual}: {output}{error}");
        var json = output.ToString() + error;
        if (code == 0 && args[0] == "overview" && !args.Contains("--full"))
            Assert.InRange(json.Length, 1, 3000);
        return JsonNode.Parse(json)!.AsObject();
    }

    static string[] Args(JsonNode? value) => value!.AsArray().Select(v => (string)v!).ToArray();

    GameCli<Demo, Input> Game()
    {
        string scene = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter", "level.json"));
        Write("a.json", scene);
        Write("b.json", scene.Replace("\"x\": 0", "\"x\": 17"));
        return new()
        {
            DefaultScene = Write("list.json", """{"format":1,"start":"one","scenes":{"one":"a.json","two":"b.json"}}"""),
            Load = _ => throw new Exception("Expected scene list"),
            LoadSceneText = (text, _) => new Demo(text),
            Inspect = (game, id) => game.Snapshot(id)
        };
    }

    [Fact]
    public void DescribedSectionsMatchTheFullDocumentIncludingOptionalFieldsAndNull()
    {
        var cli = Game();
        var all = Read(cli, 0, "describe");
        Assert.True(all.ContainsKey("scene"));
        Assert.Null(all["scene"]);
        Assert.True(all.ContainsKey("sceneList"));
        foreach (var (name, value) in all.Where(p => p.Key != "ok"))
        {
            var one = Read(cli, 0, "describe", "--section", name);
            Assert.Equal(2, one.Count);
            Assert.True(one.ContainsKey(name) && JsonNode.DeepEquals(value, one[name]));
        }
        var pair = Read(cli, 0, "describe", "--section", "input", "--section", "cases");
        Assert.Equal(3, pair.Count);
        Assert.True(JsonNode.DeepEquals(all["cases"], pair["cases"]));
        Assert.True(JsonNode.DeepEquals(all["input"], pair["input"]));
        var message = (string)Read(cli, 2, "describe", "--section", "bad")["error"]!;
        Assert.Contains("sceneList", message);
        Assert.Contains("cases", message);
        Assert.DoesNotContain("sounds", message);
        Read(cli, 2, "describe", "--section");
        Read(cli, 2, "describe", "--section", "scene", "--command", "run");
        Read(cli, 2, "run", "--section", "input");
        Read(cli, 2, "run", "--ticks", "0", "--ticks", "0");
        Assert.Contains("--full", Read(cli, 0, "describe", "--command", "overview")["options"]!.ToString());
    }

    [Fact]
    public void SceneAndInputComeFromTheSelectedGameWithoutGraphics()
    {
        var cli = Game();
        Write("cases.json", """[{"name":"step","inputs":[{"ticks":1,"input":{"right":true}}],"observe":[0,1]}]""");
        var initial = Read(cli, 0, "overview");
        Assert.True(JsonNode.DeepEquals(Read(cli, 0, "describe")["input"], initial["input"]));
        Assert.NotNull(initial["input"]!["properties"]!["right"]);
        Assert.Equal(0, (int)initial["tick"]!);
        Assert.DoesNotContain("--render", initial.ToJsonString());
        Assert.Contains("cases.json", initial["data"]!.ToString());
        Assert.Equal("verify", Args(initial["check"])[0]);
        Read(cli, 0, Args(initial["check"]));
        var selected = Read(cli, 0, "overview", "--start-scene", "two");
        Assert.Equal("two", (string)selected["scene"]!);
        Assert.False(JsonNode.DeepEquals(initial["state"], selected["state"]));
        Assert.True(JsonNode.DeepEquals(selected["state"],
            Read(cli, 0, "run", "--ticks", "0", "--start-scene", "two")["state"]));
        Read(cli, 0, Args(selected["check"]));
        Read(cli, 2, "overview", "--start-scene", "absent");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void SelectedStartDoesNotOverrideTheSuiteOrRecordedStart(int format)
    {
        var cli = Game();
        var list = SceneList.Parse(File.ReadAllText(cli.DefaultScene), name => File.ReadAllText(Path.Combine(root, name)))!;
        var game = Demo.FromScenes(list, text => new Demo(text), "one");
        var tape = new Replay<Input>([new(1, new(true))], format == 2 ? ReplayMetadata.Capture(game, list.Hash) : null);
        string path = Path.Combine(root, "tape.json");
        using (var stream = File.Create(path)) tape.Write(stream);
        Assert.Equal(format, Replay<Input>.Read(path).Format);
        Write("cases.json", GameJson.Write(new[]
        {
            new { name = "first", replay = path, checks = new[] { new { tick = 0, scene = "one" } } }
        }));

        var normal = Read(cli, 0, "overview");
        Assert.Equal("verify", Args(normal["check"])[0]);
        Assert.Equal(1, (int)Read(cli, 0, Args(normal["check"]))["count"]!);
        var other = Read(cli, 0, "overview", "--start-scene", "two");
        var check = Args(other["check"]);
        var initial = Read(cli, 0, check);
        Assert.Equal(new[] { "run", "--ticks", "0", "--start-scene", "two" }, check);
        Assert.Equal("two", (string)initial["scene"]!);
        Assert.True(JsonNode.DeepEquals(other["state"], initial["state"]));
        Assert.Contains("cases", other["note"]!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NestedDataIncludesPlayableFilesAndSkipsGeneratedAndHiddenDirectories()
    {
        var cli = Game();
        foreach (string folder in new[] { "prefabs", "bin", "obj", "lib", ".cache" })
        {
            Directory.CreateDirectory(Path.Combine(root, "levels", folder));
            Write(Path.Combine("levels", folder, "bat.json"), "{}");
        }
        var data = Args(Read(cli, 0, "overview")["data"]);
        Assert.EndsWith("levels/prefabs/bat.json", Assert.Single(data, file => file.EndsWith("/bat.json")));
    }

    sealed class Counter(long seed) : Simulation<int>(60)
    {
        public long Seed => seed;
        public override bool Finished => false;
        protected override void Update(int input) => throw new Exception("Expected tick zero");
    }

    [Fact]
    public void LargeSeededGameNamesOmissionsAndCanReturnEveryValue()
    {
        var cli = new GameCli<Counter, int>
        {
            DefaultScene = "counter",
            Load = _ => throw new Exception("Expected seed"),
            LoadWithSeed = (_, seed) => new Counter(seed),
            Inspect = (g, _) => new { g.Seed, text = new string('가', 4000) }
        };
        for (int i = 0; i < 200; i++) Write($"long-file-name-{i}.json", "{}");
        string[] args = ["overview", "--data", root, "--seed", "71"];
        var shortForm = Read(cli, 0, args);
        Assert.Contains("state", Args(shortForm["truncated"]));
        Assert.Contains("data", Args(shortForm["truncated"]));
        Assert.Contains("--full true", shortForm["more"]!.ToString());
        Assert.Contains("--seed", Args(shortForm["check"]));
        Read(cli, 0, Args(shortForm["check"]));
        var full = Read(cli, 0, [.. args, "--full", "true"]);
        Assert.Equal(71, (long)full["state"]!["seed"]!);
        Assert.Equal(4000, ((string)full["state"]!["text"]!).Length);
        Assert.Equal(200, full["data"]!.AsArray().Count);
        Assert.Null(full["truncated"]);
        Read(cli, 2, "overview", "--full", "maybe");
    }
}
