using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tests;

public sealed class VerificationCaseTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("verify cases ").FullName;
    private string Cases => Path.Combine(_folder, "cases.json");
    private string Tape => Path.Combine(_folder, "replay.json");
    private int _loads;

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Game : Simulation<int>
    {
        public Game(long seed) : base(60)
        {
            RandomStreams.Register(Components);
            World.AddResource(new RandomStreams(seed));
        }

        public override bool Finished => Tick == 4;
        public int Sum { get; private set; }
        public uint Draw { get; private set; }

        protected override void Update(int input)
        {
            if (input < 0) throw new ArgumentException("bad move");
            Sum += input;
            Draw = World.GetResource<RandomStreams>().GetStream("test").NextUInt32();
        }
    }

    private Game Create(string scene, long seed)
    {
        _loads++;
        if (scene == "broken") throw new InvalidOperationException("load failed");
        return new Game(seed);
    }

    private GameCli<Game, int> Cli(bool seeded = true) => new()
    {
        DefaultScene = "default",
        Load = scene => Create(scene, 0),
        LoadWithSeed = seeded ? Create : null,
        Inspect = (g, id) => new { g.Tick, g.Sum, g.Draw, id }
    };

    private static JsonObject Invoke(GameCli<Game, int> cli, int expected, bool invalid, params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        int code = cli.Run(args, output, errors);
        Assert.True(code == expected, $"Expected {expected}, got {code}. {output}{errors}");
        Assert.Empty((invalid ? output : errors).ToString());
        string json = (invalid ? errors : output).ToString().TrimEnd();
        Assert.DoesNotContain('\n', json);
        var body = JsonNode.Parse(json)!.AsObject();
        Assert.Equal(code == 0, body["ok"]!.GetValue<bool>());
        return body;
    }

    private JsonObject Batch(string json, int code, params string[] options)
    {
        File.WriteAllText(Cases, json);
        return Invoke(Cli(), code, false, ["verify", "--cases", Cases, .. options]);
    }

    private const string Good = """{"name":"pass","inputs":[{"ticks":2,"input":5}],"checks":[{"tick":2,"expect":{"sum":10}}]}""";
    private const string Wrong = """{"name":"wrong","inputs":[{"ticks":2,"input":5}],"observe":[0,1,3],"checks":[{"tick":2,"expect":{"sum":9}}]}""";
    private const string Missing = """{"name":"missing","replay":"no-such-file.json","observe":[0]}""";
    private const string Crash = """{"name":"crash","inputs":[{"ticks":1,"input":2},{"ticks":2,"input":-1}],"observe":[1,2]}""";

    [Fact]
    public void AllResultsAreIndependentAndHighestExitCodeWins()
    {
        string[] cases = [Wrong, Missing, Crash, Good];
        JsonObject[] RunInOrder(IEnumerable<string> items)
        {
            var result = Batch("[" + string.Join(",", items) + "]", 3);
            Assert.Equal(4, (int)result["count"]!);
            Assert.Equal(3, (int)result["failed"]!);
            Assert.NotNull(result["issueGuide"]);
            return result["results"]!.AsArray().Select(r => r!.AsObject()).ToArray();
        }

        var first = RunInOrder(cases);
        var second = RunInOrder(cases.Reverse());
        for (int i = 0; i < cases.Length; i++)
        {
            Assert.True(JsonNode.DeepEquals(first[i], second[^(i + 1)]));
            Assert.False(first[i].ContainsKey("issueGuide"));
        }
        Assert.Equal("state.sum", (string?)first[0]["path"]);
        Assert.Equal(2, (int)first[0]["tick"]!);
        Assert.Equal(9, (int)first[0]["expected"]!);
        Assert.Equal(10, (int)first[0]["actual"]!);
        Assert.Equal(2, first[0]["observations"]!.AsArray().Count);
        Assert.NotNull(first[1]["error"]);
        Assert.Equal(2, (int)first[2]["tick"]!);
        Assert.Equal("verify", (string?)first[2]["phase"]);
        Assert.Equal("ArgumentException", (string?)first[2]["exception"]);
        Assert.Equal("bad move", (string?)first[2]["error"]);
        Assert.DoesNotContain("stackTrace", first[2].ToJsonString());
        Assert.Contains("--case", first[2]["retry"]!.ToString());
        Assert.Equal("pass", (string?)first[3]["name"]);
        Assert.True((bool)first[3]["ok"]!);
        Assert.Equal(1, (int)first[3]["checks"]!);
        Assert.False((bool)first[3]["finished"]!);
        Batch($"[{Missing},{Wrong},{Good}]", 2);
        Batch($"[{Wrong},{Good}]", 1);
        var only = Batch($"[{Crash},{Good},{Missing}]", 0, "--case", "pass");
        Assert.Single(only["results"]!.AsArray());
    }

    [Fact]
    public void ExternalChecksAndLoadErrorsAreLocalToTheCase()
    {
        var batch = Batch("""
            [{"name":"missingChecks","inputs":[{"ticks":1,"input":0}],"checks":"absent.json"},
             {"name":"load","scene":"broken","inputs":[{"ticks":1,"input":0}],"observe":[0]},
             {"name":"later","inputs":[{"ticks":1,"input":2}],"observe":[0]}]
            """, 3);
        var results = batch["results"]!;
        Assert.NotNull(results[0]!["error"]);
        Assert.Equal("load", (string?)results[1]!["phase"]);
        Assert.Equal(0, (int)results[1]!["tick"]!);
        Assert.True((bool)results[2]!["ok"]!);
    }

    [Fact]
    public void SeededInlineAndRecordedInputsMatchRunAtEveryTick()
    {
        const string inputs = """[{"ticks":1,"input":2},{"ticks":2,"input":3}]""";
        File.WriteAllText(Tape, inputs);
        var cases = $$$"""
            [{"name":"inline","inputs":{{{inputs}}},"seed":17,"entity":"one","observe":[0,1,2,3,4],
              "checks":[{"tick":1,"expect":{"sum":2}},{"tick":4,"expect":{"sum":8}}]},
             {"name":"file","replay":{{{GameJson.Write(Tape)}}},"seed":17,"entity":"one","observe":[0,1,2,3,4]}]
            """;
        var results = Batch(cases, 0)["results"]!;
        Assert.True((bool)results[0]!["finished"]!);
        Assert.Equal(2, (int)results[0]!["checks"]!);
        Assert.Equal(0, (int)results[1]!["checks"]!);
        Assert.True(JsonNode.DeepEquals(results[0]!["observations"], results[1]!["observations"]));
        for (int tick = 0; tick <= 4; tick++)
        {
            var run = Invoke(Cli(), 0, false, "run", "--entity", "one", "--replay", Tape,
                "--seed", "17", "--ticks", tick.ToString());
            var observed = results[0]!["observations"]![tick]!;
            Assert.Equal(tick, (int)observed["tick"]!);
            Assert.True(JsonNode.DeepEquals(run["state"], observed["state"]));
        }
    }

    [Fact]
    public void EarlyFinishIsAMismatchAndKeepsObservations()
    {
        var result = Batch("""[{"name":"short","inputs":[{"ticks":8,"input":1}],"observe":[0,4,5]}]""", 1);
        var row = result["results"]![0]!;
        Assert.Equal("tick", (string?)row["path"]);
        Assert.Equal(4, (int)row["actual"]!);
        Assert.Equal(5, (int)row["expected"]!);
        Assert.Equal(2, row["observations"]!.AsArray().Count);
    }

    [Fact]
    public void ReplayDiagnosticsNeverLeakIntoOtherCases()
    {
        var metadata = new ReplayMetadata("old-engine", "old-game", new string('a', 64), 60, 17);
        using (var stream = File.Create(Tape)) new Replay<int>([new(1, 1)], metadata).Write(stream);
        string file = GameJson.Write(Tape);
        var result = Batch($$"""
            [{"name":"versions","replay":{{file}},"sceneMismatch":"allow","observe":[1]},
             {"name":"badSeed","replay":{{file}},"seed":7,"observe":[1]},{{Good}}]
            """, 2);
        Assert.False(result.ContainsKey("warnings"));
        Assert.Equal(3, result["results"]![0]!["warnings"]!.AsArray().Count);
        Assert.Contains("seed", result["results"]![1]!["error"]!.ToString());
        Assert.Null(result["results"]![2]!["warnings"]);
    }

    [Fact]
    public void InvalidDocumentsAreRejectedBeforeAnyGameIsCreatedEvenWithFilter()
    {
        void Reject(string json)
        {
            File.WriteAllText(Cases, json);
            var body = Invoke(Cli(), 2, true, "verify", "--cases", Cases, "--case", "pass");
            Assert.Contains("$", body["error"]!.ToString());
            Assert.Equal(0, _loads);
        }
        Reject("[]");
        Reject("{}");
        Reject("[{");
        Reject($"[{Good},{Good}]");
        foreach (string fields in new[]
        {
            "", """ "extra":0,"observe":[1] """, """ "observe":[] """, """ "observe":[-1] """,
            """ "observe":[1,1] """, """ "observe":[2,1] """, """ "observe":[1.2] """,
            """ "observe":[1],"observe":[2] """, """ "observe":[0],"inputs":[] """,
            """ "checks":[] """, """ "checks":[{"tick":-1,"expect":{"sum":1}}] """,
            """ "checks":[{"tick":1,"expect":{}}] """, """ "checks":[{"tick":1,"expect":{"x":0},"unknown":1}] """,
            """ "checks":[{"tick":1,"expect":{"x":1}},{"tick":1,"expect":{"x":2}}] """,
            """ "observe":[0],"seed":-1 """, """ "observe":[0],"seed":9007199254740992 """,
            """ "observe":[0],"sceneMismatch":"deny" """, """ "observe":[0],"scene":null """,
            """ "observe":[0],"entity":"" """, """ "observe":null """,
            "\"observe\":[" + string.Join(",", Enumerable.Range(0, 21)) + "]"
        })
            Reject($"[{Good},{{\"name\":\"late\",\"replay\":\"x\"{(fields == "" ? "" : "," + fields)}}}]");
        foreach (var bad in new[]
        {
            """{"name":"","replay":"a","observe":[0]}""", """{"replay":"a","observe":[0]}""",
            """{"name":"late","observe":[0]}""",
            """{"name":"late","inputs":[{"ticks":0,"input":2}],"observe":[0]}""",
            """{"name":"late","inputs":[{"ticks":2,"input":2,"x":0}],"observe":[0]}""",
            """{"name":"late","inputs":[{"ticks":2,"input":2}],"sceneMismatch":"allow","observe":[0]}"""
        }) Reject($"[{Good},{bad}]");
        var many = Enumerable.Range(0, 100).Select(i => Good.Replace("pass", $"test{i}"));
        Reject($"[{Good},{string.Join(",", many)}]");
    }

    [Fact]
    public void InvalidNestedValuesIdentifyTheirPositionWithoutLoading()
    {
        foreach (var (broken, path) in new[]
        {
            (Good.Replace("""[{"ticks":2,"input":5}]""", "[]"), ".inputs"),
            (Good.Replace("\"ticks\":2", "\"ticks\":0"), ".inputs[0].ticks"),
            (Good.Replace("\"tick\":2", "\"tick\":-1"), ".checks[0].tick"),
            (Good.Replace("\"tick\":2", "\"tick\":\"two\""), ".checks[0].tick"),
            (Good.Replace("\"sum\":10", ""), ".checks[0].expect"),
            (Wrong.Replace("[0,1,3]", "[0,1,1]"), ".observe[2]"),
            (Missing.Replace("missing", "pass"), ".name")
        })
        {
            string second = path == ".name" ? broken : broken.Replace("pass", "late");
            File.WriteAllText(Cases, $"[{Good},{second}]");
            var body = Invoke(Cli(), 2, true, "verify", "--cases", Cases);
            Assert.Contains("$[1]" + path, body["error"]!.ToString());
            Assert.Equal(0, _loads);
        }
    }

    [Fact]
    public void NamesAndOptionConflictsAreReportedBeforeLoading()
    {
        File.WriteAllText(Cases, $"[{Good},{Wrong}]");
        var cli = Cli();
        foreach (string option in new[] { "--seed", "--scene", "--entity", "--scene-mismatch", "--checks", "--replay", "--ticks" })
            Invoke(cli, 2, true, "verify", "--cases", Cases, option, "1");
        Invoke(cli, 2, true, "verify", "--case", "pass");
        var error = Invoke(cli, 2, true, "verify", "--cases", Cases, "--case", "unknown");
        Assert.Contains("pass", error["error"]!.ToString());
        Assert.Contains("wrong", error["error"]!.ToString());
        File.WriteAllText(Cases, """[{"name":"s","seed":1,"replay":"x","observe":[1]}]""");
        Invoke(Cli(false), 2, true, "verify", "--cases", Cases);
        Assert.Equal(0, _loads);
    }

    [Fact]
    public void DescribesLimitsAndInputShape()
    {
        Assert.Contains("verify --cases", Invoke(Cli(), 0, false, "--help").ToJsonString());
        var schema = Invoke(Cli(), 0, false, "describe")["cases"]!;
        Assert.Equal(100, (int)schema["maxItems"]!);
        var props = schema["items"]!["properties"]!;
        Assert.Equal(20, (int)props["observe"]!["maxItems"]!);
        Assert.NotNull(props["seed"]);
        Assert.NotNull(props["inputs"]);
        Assert.NotNull(props["checks"]);
        Assert.Null(Invoke(Cli(false), 0, false, "describe")["cases"]!["items"]!["properties"]!["seed"]);
    }
}
