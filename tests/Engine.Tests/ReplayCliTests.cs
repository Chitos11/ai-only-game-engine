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

    [Fact]
    public void RecordingIsOnlyPublishedAfterPlayAndCannotReplaceAnotherWriter()
    {
        bool visible = false;
        Invoke(Cli(play: (_, tape) =>
        {
            visible = File.Exists(Tape);
            tape!.Append(7);
        }), 0, "play", "--record", Tape);
        Assert.False(visible);
        Assert.Equal(1, JsonNode.Parse(File.ReadAllText(Tape))!["inputs"]![0]!["ticks"]!.GetValue<int>());
        File.Delete(Tape);

        Invoke(Cli(play: (_, _) => File.WriteAllText(Tape, "another writer")), 2, "play", "--record", Tape);
        Assert.Equal("another writer", File.ReadAllText(Tape));
        Assert.Equal(3, Directory.GetFiles(_dir).Length);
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
    [InlineData("trace")]
    [InlineData("diff")]
    public void EveryReplayCommandChecksTheSceneBeforeRunningAndWarnsOnlyWithConsent(string command)
    {
        var recorded = Record(739245);
        string trace = Path.Combine(_dir, "round.jsonl");
        if (command == "diff") Invoke(Cli(739245), 0, "trace", "--out", trace, "--replay", Tape);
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
            "trace" => ["--out", trace],
            "diff" => ["--before", trace],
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
        saved[field] = "9.87.654-old+build";
        File.WriteAllText(Tape, saved.ToJsonString());
        File.WriteAllText(Checks, """[{"tick":1,"expect":{"tick":9}}]""");
        var mismatch = Invoke(Cli(), 1, "verify", "--replay", Tape, "--checks", Checks);
        Assert.Equal("state.tick", mismatch["path"]!.GetValue<string>());
        var warning = Assert.Single(mismatch["warnings"]!.AsArray())!.ToString();
        Assert.Contains(field, warning);
        Assert.Contains(current, warning);
        Assert.Contains("9.87.654-old", warning);
        Invoke(Cli(), 0, "report", "--replay", Tape, "--checks", Checks, "--out", Draft);
        string draft = File.ReadAllText(Draft);
        Assert.Contains(field, draft);
        Assert.DoesNotContain("9.87.654-old", draft);
    }

    [Fact]
    public void AChangedFileIsDiagnosedBeforeTheNewSceneCanFailToLoad()
    {
        string recorded = Record()["sceneHash"]!.GetValue<string>();
        File.WriteAllText(Scene, "broken scene");
        var cli = new GameCli<Trial, int>
        {
            DefaultScene = Scene,
            Load = _ => throw new InvalidDataException("Cannot load this scene."),
            Inspect = (_, _) => new { }
        };
        var error = Invoke(cli, 2, "run", "--replay", Tape)["error"]!.ToString();
        Assert.Contains(recorded, error);
        Assert.Contains(SceneHash.FromFile(Scene), error);
        var allowed = Invoke(cli, 2, "run", "--replay", Tape, "--scene-mismatch", "allow");
        Assert.Contains("Cannot load", allowed["error"]!.ToString());
        Assert.Single(allowed["warnings"]!.AsArray());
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
    public void SeedDiagnosticsGiveBothValuesLocallyButOnlyAPlaceholderInDrafts()
    {
        var cli = new GameCli<Trial, int>
        {
            DefaultScene = Scene,
            Load = _ => new Trial(null),
            LoadWithSeed = (_, seed) => new Trial(seed),
            Inspect = (game, _) => new { game.Tick }
        };
        Record(739245);
        var result = Invoke(cli, 2, "report", "--out", Draft, "--replay", Tape, "--seed", "927381");
        string draft = File.ReadAllText(Draft);
        Assert.Contains("--seed SEED", draft);
        Assert.DoesNotContain("739245", draft);
        Assert.DoesNotContain("927381", draft);
        Assert.Contains("739245", result["error"]!.ToString());
        Assert.Contains("927381", result["error"]!.ToString());
        var mismatch = Invoke(Cli(888221), 2, "run", "--replay", Tape)["error"]!.ToString();
        Assert.Contains("739245", mismatch);
        Assert.Contains("888221", mismatch);
    }

    [Theory]
    [InlineData(null, 832145L)]
    [InlineData(832145L, null)]
    public void MissingSeedIsExplicit(long? recorded, long? current)
    {
        Record(recorded);
        string error = Invoke(Cli(current), 2, "run", "--replay", Tape)["error"]!.ToString();
        Assert.Contains("832145", error);
        Assert.Contains("absent", error);
    }

    [Fact]
    public void RecordUsesTheInitialRandomResourceAndDraftRedactsSeedChecks()
    {
        var cli = Cli(468153, (game, tape) =>
        {
            game.World.SetResource(new RandomStreams(17));
            tape!.Append(2);
        });
        Invoke(cli, 0, "play", "--record", Tape);
        Assert.Equal(468153, Replay<int>.Read(Tape).Metadata!.Seed);
        Invoke(cli, 0, "run", "--replay", Tape);
        File.WriteAllText(Checks, """[{"tick":0,"expect":{"seed":911328}}]""");
        var checking = new GameCli<Trial, int>
        {
            DefaultScene = Scene,
            Load = _ => new Trial(468153),
            Inspect = (game, _) => new { game.World.GetResource<RandomStreams>().Seed }
        };
        Invoke(checking, 0, "report", "--replay", Tape, "--checks", Checks, "--out", Draft);
        string text = File.ReadAllText(Draft);
        Assert.Contains("state.seed", text);
        Assert.DoesNotContain("468153", text);
        Assert.DoesNotContain("911328", text);
    }

    [Fact]
    public void SeededPlaybackUsesTheRecordedSeedAndMatchesEveryHashAfterRestart()
    {
        var hashes = new List<string>();
        var cli = new GameCli<Trial, int>
        {
            DefaultScene = Scene,
            RegisterComponents = RandomStreams.Register,
            Load = _ => throw new InvalidOperationException("Expected the seed-aware loader."),
            LoadWithSeed = (_, seed) => new Trial(seed),
            Inspect = (game, _) => new { game.World.GetResource<RandomStreams>().Seed },
            Play = (game, tape) =>
            {
                var seed = game.World.GetResource<RandomStreams>().Seed;
                game.Step(9);
                tape!.Append(9);
                game = new Trial(seed);
                tape.Clear();
                hashes.Add(game.StateHash());
                for (int i = 0; i < 10; i++)
                {
                    tape.Append(i);
                    game.Step(i);
                    hashes.Add(game.StateHash());
                }
            }
        };
        Assert.Contains("--seed", Invoke(cli, 0, "--help")["commands"]!["play"]!.ToJsonString());
        Assert.Equal(0, Invoke(cli, 0, "run")["state"]!["seed"]!.GetValue<long>());
        string legacy = Path.Combine(_dir, "legacy.json");
        File.WriteAllText(legacy, """[{"ticks":2,"input":1}]""");
        var seededV1 = Invoke(cli, 0, "run", "--replay", legacy, "--seed", "89");
        Assert.Equal(89, seededV1["state"]!["seed"]!.GetValue<long>());
        Assert.False(seededV1.ContainsKey("warnings"));
        foreach (string invalid in new[] { "-1", "9007199254740992", "1.5", "1e2", "abc" })
            Invoke(cli, 2, "run", "--seed", invalid);
        foreach (long seed in new[] { 19L, RandomStreams.MaxSeed })
        {
            string path = Path.Combine(_dir, $"{seed}.json");
            hashes.Clear();
            Invoke(cli, 0, "play", "--seed", seed.ToString(), "--record", path);
            Assert.Equal(seed, Replay<int>.Read(path).Metadata!.Seed);
            Assert.Equal(10, Replay<int>.Read(path).Inputs.Length);
            string[] run = ["run", "--replay", path];
            Assert.Equal(seed, Invoke(cli, 0, run)["state"]!["seed"]!.GetValue<long>());
            Invoke(cli, 0, [.. run, "--seed", seed.ToString()]);
            Invoke(cli, 2, [.. run, "--seed", "0"]);
            for (int i = 0; i < hashes.Count; i++)
            {
                var snapshot = Invoke(cli, 0, "snapshot", "--replay", path, "--ticks", i.ToString());
                Assert.Equal(hashes[i], snapshot["hash"]!.GetValue<string>());
            }
        }
        Invoke(cli, 0, "play", "--record", Tape);
        Assert.Equal(0, Replay<int>.Read(Tape).Metadata!.Seed);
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
