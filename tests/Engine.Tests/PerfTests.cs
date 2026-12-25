using System.Text.Json.Nodes;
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
        var draws = new List<long>();
        var cli = Game(scene =>
        {
            Assert.Equal("private-scene", scene);
            loaded.Add(new Probe());
            return loaded[^1];
        }, (game, frame) =>
        {
            draws.Add(game.Tick);
            frame.Begin(10, 10);
            GC.KeepAlive(new byte[512 * 1024]);
        });
        var row = Call(cli, 0, "perf", "--ticks", "50");
        Assert.Equal(2, loaded.Count);
        Assert.All(loaded, g => Assert.Equal(23, g.Tick));
        Assert.NotSame(loaded[0], loaded[1]);
        Assert.Equal([10L, 20, 23, 10, 20, 23], draws);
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
}
