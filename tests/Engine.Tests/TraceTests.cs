using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tests;

public sealed partial class TraceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("trace-").FullName;
    private string Before => Path.Combine(_dir, "before.jsonl");
    private string After => Path.Combine(_dir, "after.jsonl");
    private string Replay => Path.Combine(_dir, "input.json");

    public TraceTests() => File.WriteAllText(Replay, """[{"ticks":2,"input":7},{"ticks":2,"input":9}]""");
    public void Dispose() => Directory.Delete(_dir, true);

    private sealed record Point(int X, int Y);
    private sealed record Stats(Point[] Items);
    private sealed record Rules(int Speed);

    private sealed class Probe : Simulation<int>
    {
        public static void Register(ComponentRegistry registry)
        {
            registry.Register<Stats>("demo.stats");
            registry.RegisterResource<Rules>("demo.rules");
        }

        public static void Spawn(World world, string id) =>
            world.Spawn(id).Add(new Stats([new(1, 2), new(3, 4)]));

        public Action<World, long>? Change;
        public long FinishAt = long.MaxValue;
        public long FailStatusAt = -1;
        public override bool Finished => Tick == FailStatusAt ? throw new InvalidOperationException("status") : Tick >= FinishAt;

        public Probe(Action<World, long>? change) : base(60)
        {
            Register(Components);
            World.AddResource(new Rules(5));
            Spawn(World, "a");
            Spawn(World, "b");
            Change = change;
            Change?.Invoke(World, 0);
        }

        protected override void Update(int input)
        {
            World.Find("b").Get<Stats>().Items[1] = new(3, 4);
            Change?.Invoke(World, Tick + 1);
        }
    }

    private GameCli<Probe, int> Cli(Action<World, long>? change = null, long finish = long.MaxValue, long failAt = -1) => new()
    {
        DefaultScene = "probe",
        RegisterComponents = Probe.Register,
        Load = _ => new Probe(change) { FinishAt = finish, FailStatusAt = failAt },
        Inspect = (_, _) => throw new InvalidOperationException("Do not query public game state.")
    };

    private static JsonObject Invoke<T, TInput>(GameCli<T, TInput> cli, int expected, params string[] args)
        where T : Simulation<TInput> where TInput : struct
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = cli.Run(args, stdout, stderr);
        Assert.True(code == expected, $"Expected {expected}, got {code}. {stdout}{stderr}");
        Assert.Empty((code >= 2 ? stdout : stderr).ToString());
        string line = (code >= 2 ? stderr : stdout).ToString().TrimEnd();
        Assert.DoesNotContain('\n', line);
        return JsonNode.Parse(line)!.AsObject();
    }

    private JsonObject Trace(string path, params string[] flags) =>
        Invoke(Cli(), 0, ["trace", "--out", path, "--replay", Replay, .. flags]);

    private static JsonObject[] Lines(string path) =>
        File.ReadLines(path).Select(line => JsonNode.Parse(line)!.AsObject()).ToArray();

    [Fact]
    public void HelpExposesWorkflowOnlyWithRegistrations()
    {
        var help = Invoke(Cli(), 0, "--help");
        Assert.Contains("--before", help["commands"]!["diff"]!.ToString());
        Assert.Contains("--fields", help["commands"]!["trace"]!.ToString());
        Assert.Contains("trace", help["workflow"]!.ToString());
        Assert.Contains("diff", help["workflow"]!.ToString());
        var empty = new GameCli<Probe, int>
        {
            DefaultScene = "empty", RegisterComponents = _ => { },
            Load = _ => new Probe(null), Inspect = (_, _) => new { }
        };
        var disabled = Invoke(empty, 0, "--help");
        Assert.Null(disabled["workflow"]);
        string json = disabled["commands"]!.ToJsonString();
        Assert.Contains("RegisterComponents", disabled["disabled"]!["trace"]!.ToString());
        Assert.Contains("RegisterComponents", disabled["disabled"]!["diff"]!.ToString());
        var bad = Invoke(Cli(), 2, "trace", "--ticks", "3");
        Assert.Contains("--to", bad["error"]!.ToString());
        Assert.DoesNotContain("trace", json);
        Assert.DoesNotContain("diff", json);
        Invoke(empty, 2, "trace", "--out", Before);
        Invoke(empty, 2, "diff", "--before", Before, "--after", After);
    }

    [Fact]
    public void TraceUsesInclusiveOffsetsCorrectInputsAndOneFinalRow()
    {
        var result = Trace(Before, "--from", "1", "--to", "6", "--every", "2");
        Assert.Equal(4, result["ticks"]!.GetValue<int>());
        var rows = Lines(Before);
        Assert.Equal(1, rows[0]["format"]!.GetValue<int>());
        Assert.Equal(60, rows[0]["tickRate"]!.GetValue<int>());
        Assert.True(rows[0].ContainsKey("seed"));
        Assert.Equal(64, rows[0]["sceneHash"]!.ToString().Length);
        Assert.Equal(1, rows[0]["selection"]!["from"]!.GetValue<int>());
        Assert.Equal(new[] { 1, 3, 5, 6 }, rows[1..^1].Select(x => x["tick"]!.GetValue<int>()));
        Assert.Equal(new[] { 7, 9, 0, 0 }, rows[1..^1].Select(x => x["input"]!.GetValue<int>()));
        Assert.Equal("range", rows[^1]["reason"]!.ToString());

        Invoke(Cli(finish: 3), 0, "trace", "--out", After, "--to", "10", "--every", "2");
        var shortRun = Lines(After);
        Assert.False(shortRun[1].ContainsKey("input"));
        Assert.Equal(new[] { 0, 2, 3 }, shortRun[1..^1].Select(x => x["tick"]!.GetValue<int>()));
        Assert.Equal("finished", shortRun[^1]["reason"]!.ToString());
    }

    [Fact]
    public void EntityOnlyOmitsResourcesAndFieldsKeepNestedPathsAndTheEntireHash()
    {
        Trace(Before, "--from", "2", "--to", "2", "--entity", "b");
        var all = Assert.Single(Lines(Before)[1..^1]);
        Assert.Empty(all["resources"]!.AsObject());
        Assert.Equal("b", Assert.Single(all["entities"]!.AsArray())!["id"]!.ToString());
        var summary = Trace(After, "--entity", "b", "--fields",
            "demo.stats.items[1].x,demo.rules,demo.stats.items[0].y,demo.stats.items[8].x");
        Assert.Contains("demo.stats.items[8].x", Assert.Single(summary["warnings"]!.AsArray())!.ToString());
        var row = Lines(After)[3];
        Assert.Equal(all["hash"]!.ToString(), row["hash"]!.ToString());
        Assert.Equal(5, row["resources"]!["demo.rules"]!["speed"]!.GetValue<int>());
        var items = row["entities"]![0]!["components"]!["demo.stats"]!["items"]!;
        Assert.Equal("""[{"y":2},{"x":3}]""", items.ToJsonString());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("4")]
    public void EntitiesAndFieldsMayExistOnlyBetweenSamples(string interval)
    {
        var cli = Cli((world, tick) =>
        {
            if (tick == 2) Probe.Spawn(world, "guest");
            if (tick == 3) world.Remove("guest");
        });
        var summary = Invoke(cli, 0, "trace", "--entity", "guest", "--fields", "demo.stats.items[0].x",
            "--every", interval, "--replay", Replay, "--out", Before);
        Assert.False(summary.ContainsKey("warnings"));
        foreach (var row in Lines(Before)[1..^1])
            Assert.Equal(row["tick"]!.GetValue<int>() == 2 ? 1 : 0, row["entities"]!.AsArray().Count);
        Invoke(cli, 2, "trace", "--from", "3", "--entity", "guest", "--replay", Replay, "--out", After);
        Assert.False(File.Exists(After));
    }

    [Theory]
    [InlineData("--from", "-1")]
    [InlineData("--from", "5")]
    [InlineData("--to", "1.2")]
    [InlineData("--every", "0")]
    [InlineData("--every", "-1")]
    [InlineData("--entity", "missing")]
    [InlineData("--fields", "demo.stats.items[-1]")]
    [InlineData("--fields", "demo.stats..x")]
    [InlineData("--fields", "demo.stats,")]
    [InlineData("--fields", "demo.unknown")]
    public void RejectsInvalidSelectionWithoutLeavingAFile(string flag, string value)
    {
        var error = Invoke(Cli(), 2, "trace", "--replay", Replay, "--out", Before, flag, value);
        if (value == "demo.unknown")
        {
            Assert.Contains("demo.stats", error["error"]!.ToString());
            Assert.Contains("demo.rules", error["error"]!.ToString());
        }
        Assert.False(File.Exists(Before));
    }

    [Fact]
    public void NeverOverwritesAndRejectsUnregisteredStateJustLikeSnapshot()
    {
        Invoke(Cli(), 2, "trace");
        Invoke(Cli(), 2, "trace", "--out", After + ".json");
        Assert.False(File.Exists(After + ".json"));
        File.WriteAllText(Before, "original");
        Invoke(Cli(), 2, "trace", "--out", Before);
        Assert.Equal("original", File.ReadAllText(Before));
        var cli = Cli((world, tick) => { if (tick == 1) world.Find("a").Add(42); });
        var expected = Invoke(cli, 2, "snapshot", "--ticks", "1");
        var error = Invoke(cli, 2, "trace", "--out", After, "--entity", "b", "--to", "1");
        Assert.Equal(expected["error"]!.ToString(), error["error"]!.ToString());
        Assert.False(File.Exists(After));
    }
}
