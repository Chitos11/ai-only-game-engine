using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tests;

public sealed class ReplayCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("recordings-").FullName;
    private string Scene => Path.Combine(_dir, "level.json");
    private string Tape => Path.Combine(_dir, "round.json");
    private string Draft => Path.Combine(_dir, "draft.md");
    private string Checks => Path.Combine(_dir, "checks.json");
    private const string Original = """{"speed":1}""";

    public ReplayCliTests()
    {
        File.WriteAllText(Scene, Original);
        File.WriteAllText(Checks, """[{"tick":2,"expect":{"tick":2}}]""");
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private sealed record Level(int Speed);
    private sealed class Trial : Simulation<int>
    {
        public Trial(long? seed) : base(60)
        {
            RandomStreams.Register(Components);
            if (seed.HasValue) World.AddResource(new RandomStreams(seed.Value));
        }

        protected override void Update(int input)
        {
            if (World.HasResource<RandomStreams>())
                World.GetResource<RandomStreams>().GetStream("loot").NextUInt32();
        }
    }

    private GameCli<Trial, int> Cli(long? seed = null, Action<Trial, Recording<int>?>? play = null) => new()
    {
        DefaultScene = Scene,
        SceneType = typeof(Level),
        Load = _ => new Trial(seed),
        RegisterComponents = RandomStreams.Register,
        Inspect = (game, _) => new { game.Tick },
        Capture = (_, path) => File.WriteAllText(path, "captured"),
        Play = play ?? ((game, recording) =>
        {
            recording!.Append(2);
            recording.Append(2);
        })
    };

    private static JsonObject Invoke(GameCli<Trial, int> cli, int expected, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = cli.Run(args, stdout, stderr);
        Assert.True(code == expected, $"Expected {expected}, got {code}. {stdout}{stderr}");
        Assert.Empty((code >= 2 ? stdout : stderr).ToString());
        return JsonNode.Parse((code >= 2 ? stderr : stdout).ToString())!.AsObject();
    }

    private JsonObject Record(long? seed = null)
    {
        Invoke(Cli(seed), 0, "play", "--record", Tape);
        return JsonNode.Parse(File.ReadAllText(Tape))!.AsObject();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordKeepsInitialSceneAndLastRoundEvenOnFailure(bool fail)
    {
        string hash = Invoke(Cli(), 0, "validate")["sceneHash"]!.GetValue<string>();
        var cli = Cli(play: (game, tape) =>
        {
            tape!.Append(8);
            tape.Clear();
            File.WriteAllText(Scene, """{"speed":2}""");
            tape.Append(4);
            game.Step(4);
            if (fail) throw new InvalidOperationException("stopped");
        });
        var result = Invoke(cli, fail ? 3 : 0, "play", "--record", Tape);
        if (fail) Assert.True(result["recordingSaved"]!.GetValue<bool>());
        var saved = JsonNode.Parse(File.ReadAllText(Tape))!.AsObject();
        Assert.Equal(2, saved["format"]!.GetValue<int>());
        Assert.Equal(60, saved["tickRate"]!.GetValue<int>());
        Assert.Equal(hash, saved["sceneHash"]!.GetValue<string>());
        Assert.False(saved.ContainsKey("seed"));
        Assert.Equal(4, Assert.Single(saved["inputs"]!.AsArray())!["input"]!.GetValue<int>());
        Invoke(cli, 2, "run", "--replay", Tape);
        File.WriteAllText(Scene, "  { \"speed\" : 1.0e0 }\r\n");
        var replay = Invoke(cli, 0, "run", "--replay", Tape);
        Assert.Equal(1, replay["tick"]!.GetValue<int>());
        Assert.False(replay.ContainsKey("warnings"));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("verify")]
    [InlineData("validate")]
    [InlineData("inspect")]
    [InlineData("snapshot")]
    [InlineData("capture")]
    [InlineData("report")]
    public void EveryReplayCommandChecksTheSceneBeforeRunningAndWarnsOnlyWithConsent(string command)
    {
        var recorded = Record(739245);
        string before = recorded["sceneHash"]!.GetValue<string>();
        File.WriteAllText(Scene, """{"speed":3}""");
        var cli = Cli(739245);
        string now = Invoke(cli, 0, "validate")["sceneHash"]!.GetValue<string>();
        Assert.NotEqual(before, now);
        string image = Path.Combine(_dir, "frame.png");
        string[] extra = command switch
        {
            "verify" => ["--checks", Checks],
            "capture" => ["--out", image],
            "report" => ["--out", Draft],
            _ => []
        };
        string[] args = [command, "--replay", Tape, .. extra];
        var message = Invoke(cli, 2, args)["error"]!.GetValue<string>();
        Assert.Contains(before, message);
        Assert.Contains(now, message);
        Assert.Contains("--scene-mismatch allow", message);
        Assert.False(File.Exists(image));
        if (command == "report")
        {
            CheckDraft();
            File.Delete(Draft);
        }
        Invoke(cli, 2, [.. args, "--scene-mismatch", "ignore"]);
        var result = Invoke(cli, 0, [.. args, "--scene-mismatch", "allow"]);
        string warning = Assert.Single(result["warnings"]!.AsArray())!.ToString();
        Assert.Contains(before, warning);
        Assert.Contains(now, warning);
        if (command == "capture") Assert.True(File.Exists(image));
        if (command == "report") CheckDraft();

        void CheckDraft()
        {
            string text = File.ReadAllText(Draft);
            Assert.Contains("sceneHash", text);
            Assert.DoesNotContain(before, text);
            Assert.DoesNotContain(now, text);
            Assert.DoesNotContain("739245", text);
            Assert.DoesNotContain(_dir, text);
        }
    }

    [Theory]
    [InlineData("engineVersion")]
    [InlineData("gameVersion")]
    public void VerifyRetainsVersionWarningsEvenWhenChecksFail(string field)
    {
        var saved = Record();
        string current = saved[field]!.GetValue<string>().Split('+')[0];
        Assert.NotEmpty(current);
        saved[field] = current + "+another.commit";
        File.WriteAllText(Tape, saved.ToJsonString());
        Assert.False(Invoke(Cli(), 0, "run", "--replay", Tape).ContainsKey("warnings"));
        saved[field] = "0.0.1+old";
        File.WriteAllText(Tape, saved.ToJsonString());
        File.WriteAllText(Checks, """[{"tick":1,"expect":{"tick":9}}]""");
        var mismatch = Invoke(Cli(), 1, "verify", "--replay", Tape, "--checks", Checks);
        Assert.Equal("state.tick", mismatch["path"]!.GetValue<string>());
        var warning = Assert.Single(mismatch["warnings"]!.AsArray())!.ToString();
        Assert.Contains(field, warning);
        Assert.Contains(current, warning);
        Assert.Contains("0.0.1", warning);
        Invoke(Cli(), 0, "report", "--replay", Tape, "--checks", Checks, "--out", Draft);
        string draft = File.ReadAllText(Draft);
        Assert.Contains(field, draft);
        Assert.DoesNotContain("0.0.1", draft);
    }

    [Fact]
    public void AllowCannotBypassTickRateOrSeedChecks()
    {
        var saved = Record(739245);
        var cli = Cli(739245);
        Assert.Equal(739245, saved["seed"]!.GetValue<long>());
        Invoke(cli, 0, "run", "--replay", Tape);
        Invoke(cli, 2, "run", "--seed", "739245");
        Invoke(Cli(), 2, "run", "--replay", Tape);
        Invoke(Cli(7), 2, "run", "--replay", Tape, "--scene-mismatch", "allow");
        Invoke(Cli(7), 2, "report", "--out", Draft, "--replay", Tape);
        Assert.Contains("seed", File.ReadAllText(Draft));
        Assert.DoesNotContain("739245", File.ReadAllText(Draft));
        saved.Remove("seed");
        File.WriteAllText(Tape, saved.ToJsonString());
        Invoke(cli, 2, "run", "--replay", Tape);
        saved["tickRate"] = 30;
        File.WriteAllText(Tape, saved.ToJsonString());
        var error = Invoke(Cli(), 2, "run", "--replay", Tape, "--scene-mismatch", "allow");
        Assert.Contains("tickRate", error["error"]!.ToString());
    }

    [Fact]
    public void HelpAndDescribeExposeSupportedFlagsAndBothRecordingForms()
    {
        var help = Invoke(Cli(), 0, "--help");
        foreach (var (_, flags) in help["commands"]!.AsObject())
        {
            string json = flags!.ToJsonString();
            Assert.Equal(json.Contains("--replay"), json.Contains("--scene-mismatch"));
            Assert.DoesNotContain("--seed", json);
        }
        var schema = Invoke(Cli(), 0, "describe")["replay"]!;
        Assert.Equal(2, schema["oneOf"]!.AsArray().Count);
        Assert.Contains("sceneHash", schema.ToJsonString());
    }
}
