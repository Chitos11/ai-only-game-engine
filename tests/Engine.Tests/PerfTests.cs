using System.Drawing;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Cli;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Tests;

public class PerfTests
{
    private sealed class Probe : Simulation<int>
    {
        public Probe(bool registered = true) : base(60)
        {
            if (registered) Components.RegisterResource<int>("test.value");
            World.AddResource(0);
            World.Spawn("actor");
        }

        public bool Fail { get; init; }
        public override bool Finished => Tick == 23;
        protected override void Update(int input)
        {
            if (Fail && Tick == 2) throw new InvalidDataException("Bad update");
            World.SetResource(World.GetResource<int>() + input + 1);
        }
    }

    private static GameCli<Probe, int> Game(Func<string, Probe>? load = null, Action<Probe, Frame2D>? draw = null) => new()
    {
        DefaultScene = "private-scene",
        Load = load ?? (_ => new Probe()),
        Inspect = (game, _) => game.World.GetResource<int>(),
        DrawFrame = draw,
        OpenView = (_, _) => throw new Exception("Headless only")
    };

    private static JsonNode Call(GameCli<Probe, int> cli, int code, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int actual = cli.Run(args, output, error);
        Assert.True(code == actual, $"Expected {code}, got {actual}: {output}{error}");
        Assert.Empty((code == 0 ? error : output).ToString());
        var line = (code == 0 ? output : error).ToString();
        Assert.Single(line.TrimEnd().Split('\n'));
        return JsonNode.Parse(line)!;
    }

    [Fact]
    public void WarmupAndMeasurementUseFreshGamesAndRecordOnlyActualWork()
    {
        var loaded = new List<Probe>();
        var draws = new List<(Probe Game, long Tick)>();
        var cli = Game(scene =>
        {
            Assert.Equal("private-scene", scene);
            loaded.Add(new Probe());
            return loaded[^1];
        }, (game, frame) =>
        {
            draws.Add((game, game.Tick));
            frame.Begin(10, 10);
            GC.KeepAlive(new byte[512 * 1024]);
        });
        var row = Call(cli, 0, "perf", "--ticks", "50");
        Assert.Equal(2, loaded.Count);
        Assert.All(loaded, g => Assert.Equal(23, g.Tick));
        Assert.NotSame(loaded[0], loaded[1]);
        Assert.Equal([10L, 20, 23], draws.Where(d => d.Game == loaded[0]).Select(d => d.Tick).Distinct());
        Assert.Equal([10L, 20, 23], draws.Where(d => d.Game == loaded[1]).Select(d => d.Tick));
        Assert.Equal(23, (long)row["tick"]!);
        Assert.Equal(1, (int)row["entities"]!);
        Assert.True((bool)row["finished"]!);
        Assert.Equal(loaded[0].StateHash(), (string?)row["hash"]);
        Assert.Equal(loaded[1].StateHash(), (string?)row["hash"]);
        Assert.DoesNotContain("private-scene", row.ToJsonString());
        foreach (string key in new[] { "os", "architecture", "dotnet", "engineCommit", "optimized" })
            Assert.NotNull(row[key]);
        foreach (string key in new[] { "step", "snapshot", "draw" })
        {
            var metric = row[key]!;
            Assert.Equal(key == "step" ? 23 : 3, (int)metric["count"]!);
            Assert.InRange((double)metric["medianUs"]!, 0, (double)metric["p95Us"]!);
            Assert.True((double)metric["p95Us"]! <= (double)metric["maxUs"]!);
            Assert.True((double)metric["allocatedBytes"]! >= 0);
            Assert.Equal(key == "draw", (double)metric["allocatedBytes"]! >= 512 * 1024);
        }
    }

    private sealed class SaveCounter : IJsonOnSerializing
    {
        [JsonIgnore] public int Calls;
        public void OnSerializing() => Calls++;
    }

    [Fact]
    public void AShortReplayWarmsBothOperationsWithoutAddingMeasuredSamples()
    {
        var saves = new List<SaveCounter>();
        int warmDraws = 0, measuredDraws = 0;
        var cli = Game(_ =>
        {
            var game = new Probe();
            var counter = new SaveCounter();
            saves.Add(counter);
            game.Components.RegisterResource<SaveCounter>("test.calls");
            game.World.AddResource(counter);
            return game;
        }, (game, frame) =>
        {
            frame.Begin(10, 10);
            if (saves.Count == 1) warmDraws++;
            else measuredDraws++;
        });
        var row = Call(cli, 0, "perf", "--ticks", "1");
        Assert.Equal(2, saves.Count);
        Assert.InRange(warmDraws, 2, 700);
        Assert.Equal(2 * warmDraws, saves[0].Calls); // snapshot and post-draw state guard
        Assert.Equal(1, measuredDraws);
        Assert.Equal(2, saves[1].Calls);
        foreach (string metric in new[] { "step", "draw", "snapshot" })
            Assert.Equal(1, (int)row[metric]!["count"]!);
    }

    [Fact]
    public void DisplayListGrowthIsPaidOnlyInWarmupEvenWhenTheLastFrameIsLargest()
    {
        Frame2D? first = null;
        bool reused = true;
        var cli = Game(draw: (game, frame) =>
        {
            first ??= frame;
            reused &= ReferenceEquals(first, frame);
            frame.Begin(100, 100);
            for (int i = 0; i < (game.Tick == 23 ? 200 : 50); ++i)
                frame.Rectangle(new(0, 0, 10, 10), Color.Red);
        });
        var row = Call(cli, 0, "perf", "--ticks", "23");
        Assert.Equal(0d, (double)row["draw"]!["allocatedBytes"]!);
        Assert.True(reused);
        Assert.Equal(3, (int)row["draw"]!["count"]!);
    }

    [Fact]
    public void TheMeasuredPassStillRejectsDrawMutationAfterSuccessfulWarmup()
    {
        int loads = 0;
        var cli = Game(_ => { loads++; return new Probe(); }, (game, frame) =>
        {
            frame.Begin(1, 1);
            if (loads == 2) game.World.SetResource(999);
        });
        var failure = Call(cli, 3, "perf", "--ticks", "1");
        Assert.Equal("frame", (string?)failure["phase"]);
        Assert.Equal(1, (long)failure["tick"]!);
        Assert.Equal("Drawing changed the game state.", (string?)failure["error"]);
    }

    private static JsonNode CompareError(GameCli<Probe, int> cli, int code, params string[] args)
    {
        var run = Call(cli, code, ["run", .. args]);
        var perf = Call(cli, code, ["perf", .. args]);
        string Message(JsonNode result, string command)
        {
            string message = (string)result["error"]!;
            if (args[0] != "--bogus") return message;
            var flags = Call(cli, 0, "--help")["commands"]![command]!.AsArray();
            string choices = " Allowed options are " + string.Join(", ", flags.Select(f => (string)f!)) + ".";
            Assert.EndsWith(choices, message);
            return message[..^choices.Length];
        }
        Assert.Equal(Message(run, "run").Replace(" for run.", " for perf."), Message(perf, "perf"));
        foreach (var key in new[] { "errors", "errorCount", "tick", "exception", "issueGuide" })
            Assert.True(JsonNode.DeepEquals(run[key], perf[key]), key);
        return perf;
    }

    [Fact]
    public void DuplicateSceneIdsIncludeTheSameEntityAndLocationAsRun()
    {
        var cli = Game(_ =>
        {
            var game = new Probe();
            game.Components.CreateWorldFromScene("""
                {"format":1,"entities":[{"id":"pilot","components":{}},{"id":"pilot","components":{}}]}
                """);
            return game;
        });
        var error = CompareError(cli, 2, "--scene", "duplicate");
        Assert.Equal("$.entities[1].id", (string?)error["errors"]![0]!["path"]);
        Assert.Equal("pilot", (string?)error["errors"]![0]!["entity"]);
    }

    [Theory]
    [InlineData("--ticks", "abc")]
    [InlineData("--bogus", "1")]
    [InlineData("--replay", "does-not-exist.json")]
    public void InvalidArgumentsAndMissingFilesKeepRunDiagnostics(string flag, string value) =>
        CompareError(Game(), 2, flag, value);

    [Fact]
    public void UpdateFailuresIncludeTheOriginalMessageAndLocation()
    {
        var error = CompareError(Game(_ => new Probe { Fail = true }), 3, "--ticks", "4");
        Assert.Equal("Bad update", (string?)error["error"]);
        Assert.Contains("Probe.Update", (string)error["stackTrace"]!);
    }

    [Fact]
    public void ZeroTicksAndUnregisteredStateStillReturnAResult()
    {
        var cli = Game(_ => new Probe(false));
        var row = Call(cli, 0, "perf", "--ticks", "0").AsObject();
        Assert.Equal(0, (int)row["step"]!["count"]!);
        Assert.False(row.ContainsKey("snapshot"));
        Assert.False(row.ContainsKey("draw"));
        Assert.Null(row["hash"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)row["snapshotReason"]));
        var present = Call(Game(), 0, "perf");
        Assert.Equal(1, (int)present["snapshot"]!["count"]!);
        Assert.Equal(new Probe().StateHash(), (string?)present["hash"]);
        foreach (var command in new[] { "--help", "describe" })
            Assert.Contains("--ticks", Call(cli, 0, command)["commands"]!["perf"]!.ToString());
    }

    [Fact]
    public void AReplayAndSeedAreRestartedAndExtendedWithNeutralInput()
    {
        var seeds = new List<long>();
        var cli = new GameCli<Probe, int>
        {
            DefaultScene = "private-scene",
            Load = _ => throw new Exception("Expected a seed"),
            LoadWithSeed = (_, seed) => { seeds.Add(seed); return new Probe(); },
            Inspect = (game, _) => game.World.GetResource<int>()
        };
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, """[{"ticks":2,"input":3},{"ticks":1,"input":4}]""");
            var row = Call(cli, 0, "perf", "--replay", file, "--seed", "7", "--ticks", "4");
            Assert.Equal([7L, 7], seeds);
            var expected = new Probe();
            foreach (int input in new[] { 3, 3, 4, 0 }) expected.Step(input);
            Assert.Equal(expected.StateHash(), (string?)row["hash"]);
            Assert.DoesNotContain(file, row.ToJsonString());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void SuccessfulMeasurementsDoNotEchoFreeFormReplayVersions()
    {
        string file = Path.GetTempFileName();
        try
        {
            using (var stream = File.Create(file))
                new Replay<int>([new(1, 0)], new ReplayMetadata("private/build", "private/game",
                    SceneHash.Compute("private-scene"u8.ToArray()), 60)).Write(stream);
            var result = Call(Game(), 0, "perf", "--replay", file);
            Assert.Contains("engineVersion", result["warnings"]!.ToString());
            Assert.Contains("gameVersion", result["warnings"]!.ToString());
            Assert.DoesNotContain("private/", result.ToJsonString());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void OptionsAndGameFailuresKeepTheirExitCodesAndTicks()
    {
        var cli = Game(_ => new Probe { Fail = true });
        Call(cli, 2, "perf", "--ticks", "-1");
        Call(cli, 2, "perf", "--ticks", "10001");
        Call(cli, 2, "perf", "--ticks", "1", "--ticks", "2");
        Call(cli, 2, "perf", "--out", "file");
        var row = Call(cli, 3, "perf", "--ticks", "4");
        Assert.Equal(3, (long)row["tick"]!);
        Assert.Equal("perf", (string?)row["phase"]);
        Assert.Equal("InvalidDataException", (string?)row["exception"]);
        var corrupt = Game(draw: (game, frame) => { frame.Begin(10, 10); game.World.SetResource(999); });
        Assert.Equal("frame", (string?)Call(corrupt, 3, "perf", "--ticks", "1")["phase"]);
    }

    [Fact]
    public void FromIncludesThatTickAndPreservesTheFullReplayHash()
    {
        var draws = new List<long>();
        var cli = Game(draw: (game, frame) => { draws.Add(game.Tick); frame.Begin(8, 8); });
        var all = Call(cli, 0, "perf", "--ticks", "50");
        draws.Clear();
        var row = Call(cli, 0, "perf", "--from", "20", "--ticks", "50");
        Assert.Equal(20, (int)row["from"]!);
        Assert.Equal(23, (int)row["to"]!);
        Assert.Equal((string?)all["hash"], (string?)row["hash"]);
        Assert.Equal(4, (int)row["step"]!["count"]!);
        Assert.All(draws, tick => Assert.True(tick == 20 || tick == 23));
        foreach (string group in new[] { "snapshot", "draw" })
        {
            var sample = row[group]!;
            Assert.Equal(2, (int)sample["count"]!);
            Assert.Equal((double)sample["medianUs"]!, (double)sample["meanUs"]!, 7);
        }
        var last = Call(cli, 0, "perf", "--ticks", "23", "--from", "23");
        Assert.Equal(1, (int)last["step"]!["count"]!);
        Assert.Equal((double)last["step"]!["maxUs"]!, (double)last["step"]!["meanUs"]!);
        Assert.Equal(0d, (double)Call(cli, 0, "perf", "--ticks", "0")["step"]!["meanUs"]!);
        foreach (var from in new[] { "-1", "1.5", "24", "51" })
            Assert.Contains("--from", Call(cli, 2, "perf", "--ticks", "50", "--from", from)["error"]!.ToString());
    }
}
