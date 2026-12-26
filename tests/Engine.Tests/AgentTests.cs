using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Relay;

namespace Engine.Tests;

public sealed class AgentTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("agent-").FullName;
    private static string Data(string file) => Path.Combine(AppContext.BaseDirectory, "data", file);
    public void Dispose() => Directory.Delete(_folder, true);

    private (int Code, JsonElement Body) Invoke(params string[] args)
    {
        var cli = new GameCli<RelayGame, Move>
        {
            DefaultScene = Data("level.json"),
            RegisterComponents = RelayGame.RegisterComponents,
            Load = RelayGame.Load,
            Inspect = (game, id) => game.Snapshot(id)
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = cli.Run(args, output, error);
        using var json = JsonDocument.Parse(code == 2 ? error.ToString() : output.ToString());
        return (code, json.RootElement.Clone());
    }

    [Fact]
    public void DesktopEntryPointDefaultsToPlayWithoutChangingLibraryHelp()
    {
        int plays = 0;
        var cli = new GameCli<RelayGame, Move>
        {
            DefaultScene = Data("level.json"),
            Load = RelayGame.Load,
            Inspect = (game, id) => game.Snapshot(id),
            Play = (_, _) => plays++
        };
        Assert.Equal(0, cli.Run([], TextWriter.Null));
        Assert.Equal(0, cli.RunApp(["--help"], TextWriter.Null));
        Assert.Equal(0, plays);
        Assert.Equal(0, cli.RunApp([], TextWriter.Null));
        Assert.Equal(1, plays);
    }

    [Fact]
    public void HeadlessHostDefaultsToHelpAndExplainsUnavailablePresentationCommands()
    {
        var (code, help) = Invoke();
        Assert.Equal(0, code);
        Assert.True(JsonElement.DeepEquals(Invoke("--help").Body, help));
        foreach (string command in new[] { "play", "capture" })
        {
            Assert.False(help.GetProperty("commands").TryGetProperty(command, out _));
            var result = Invoke(command);
            Assert.Equal(2, result.Code);
            Assert.Contains("Windows build", result.Body.GetProperty("error").GetString());
        }
        Assert.Contains("Unknown command", Invoke("typo").Body.GetProperty("error").GetString());
    }

    [Fact]
    public void DescribeExposesRealInputAndLevelFields()
    {
        var (code, body) = Invoke("describe");
        Assert.Equal(0, code);
        var scene = body.GetProperty("scene");
        var fields = scene.GetProperty("properties");
        Assert.Equal(1, fields.GetProperty("format").GetProperty("const").GetInt32());
        var rules = fields.GetProperty("resources").GetProperty("properties").GetProperty("relay.rules");
        Assert.Equal(600, rules.GetProperty("properties").GetProperty("speed").GetProperty("maximum").GetInt32());
        Assert.DoesNotContain("relay.progress", scene.GetRawText());
        var components = fields.GetProperty("entities").GetProperty("items").GetProperty("else").GetProperty("properties")
            .GetProperty("components").GetProperty("properties");
        Assert.Equal(["kind"], components.GetProperty("relay.actor").GetProperty("required")
            .EnumerateArray().Select(x => x.GetString()));
        using var level = JsonDocument.Parse(File.ReadAllText(Data("level.json")));
        foreach (var entity in level.RootElement.GetProperty("entities").EnumerateArray())
            foreach (var property in entity.GetProperty("components").EnumerateObject())
                Assert.True(components.TryGetProperty(property.Name, out _));
        Assert.True(body.GetProperty("input").GetProperty("properties").TryGetProperty("x", out _));
        Assert.True(body.GetProperty("commands").TryGetProperty("verify", out _));
        Assert.True(body.GetProperty("commands").TryGetProperty("inspect", out _));
        var circle = body.GetProperty("components")[0];
        Assert.Equal("engine.circle2d", circle.GetProperty("name").GetString());
        Assert.Equal(1, circle.GetProperty("version").GetInt32());
        var position = circle.GetProperty("schema").GetProperty("properties").GetProperty("position");
        Assert.True(position.GetProperty("properties").TryGetProperty("x", out _));
    }

    [Theory]
    [InlineData("""[{"tick":0,"expect":{"collected":0}},{"tick":55,"expect":{"status":"running"}},{"tick":56,"expect":{"status":"hit","hitBy":"west"}}]""", 0)]
    [InlineData("""[{"tick":55,"expect":{"status":"hit"}}]""", 1)]
    [InlineData("""[{"tick":57,"expect":{"status":"hit"}}]""", 1)]
    [InlineData("""[{"tick":7,"expect":{"total":6}},{"tick":2,"expect":{"total":6}}]""", 2)]
    [InlineData("""[{"tick":1,"expect":{}}]""", 2)]
    [InlineData("""[]""", 2)]
    public void VerifyDistinguishesMismatchesFromBadTests(string checks, int expected)
    {
        string file = Path.Combine(_folder, "checks.json");
        File.WriteAllText(file, checks);
        var (code, body) = Invoke("verify", "--replay", Data("hit.json"), "--checks", file);
        Assert.Equal(expected, code);
        Assert.Equal(code == 0, body.GetProperty("ok").GetBoolean());
        if (code != 0)
        {
            var guide = body.GetProperty("issueGuide");
            Assert.EndsWith("agent-report.yml", guide.GetProperty("form").GetString());
            Assert.Contains("report --out", guide.GetProperty("draft").GetString());
        }
        if (code == 1)
        {
            Assert.NotEmpty(body.GetProperty("path").GetString()!);
            Assert.True(body.TryGetProperty("actual", out _));
        }
    }

    [Fact]
    public void ValidateAndReportExposeAllSceneErrorsInFileOrderWithoutLeakingPrivateInputIntoDraft()
    {
        string file = Path.Combine(_folder, "private-scene.json");
        string draft = Path.Combine(_folder, "report.md");
        File.WriteAllText(file, """
            {"format":1,"resources":{"relay.rules":{"timeLimitSeconds":0,"speed":601},"relay.progress":{}},
             "entities":[
               {"id":"private-name","components":{"relay.actor":{"kind":"frog"},"oops.missing":{}}},
               {"components":{"engine.circle2d":{"radius":"bad","position":{"x":1,"z":4}}},"id":"other"},
               {"id":"other","components":{},"prefab":"bad"}]}
            """);
        var (code, result) = Invoke("validate", "--scene", file);
        Assert.Equal(2, code);
        Assert.NotEmpty(result.GetProperty("error").GetString()!);
        var errors = result.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Equal(10, result.GetProperty("errorCount").GetInt32());
        Assert.Equal(10, errors.Length);
        void Check(int i, string path, string? id = null, string? component = null)
        {
            var problem = errors[i];
            Assert.Equal(path, problem.GetProperty("path").GetString());
            Assert.Equal(id != null, problem.TryGetProperty("entity", out var entity));
            if (id != null) Assert.Equal(id, entity.GetString());
            Assert.Equal(component, problem.TryGetProperty("component", out var name) ? name.GetString() : null);
            Assert.NotEmpty(problem.GetProperty("message").GetString()!);
        }
        Check(0, "$.resources['relay.rules'].timeLimitSeconds", component: "relay.rules");
        Check(1, "$.resources['relay.rules'].speed", component: "relay.rules");
        Check(2, "$.resources['relay.progress']", component: "relay.progress");
        Assert.Contains("runtime", errors[2].GetProperty("message").GetString());
        Check(3, "$.entities[0].components['relay.actor'].kind", "private-name", "relay.actor");
        Assert.Equal(["ship", "node", "drone"], errors[3].GetProperty("allowed").EnumerateArray().Select(e => e.GetString()));
        Check(4, "$.entities[0].components['oops.missing']", "private-name", "oops.missing");
        Assert.Contains("engine.circle2d", errors[4].GetProperty("allowed").EnumerateArray().Select(e => e.GetString()));
        Check(5, "$.entities[1].components['engine.circle2d'].radius", "other", "engine.circle2d");
        Check(6, "$.entities[1].components['engine.circle2d'].position.z", "other", "engine.circle2d");
        Check(7, "$.entities[1].components['engine.circle2d'].position.y", "other", "engine.circle2d");
        Check(8, "$.entities[2].id", "other");
        Check(9, "$.entities[2].prefab", "other");

        var (reportCode, report) = Invoke("report", "--scene", file, "--out", draft);
        Assert.Equal(0, reportCode);
        Assert.False(report.GetProperty("published").GetBoolean());
        Assert.Equal(10, report.GetProperty("errorCount").GetInt32());
        Assert.True(JsonElement.DeepEquals(result.GetProperty("errors"), report.GetProperty("errors")));
        string text = File.ReadAllText(draft);
        Assert.Contains("$.resources['relay.rules'].speed", text);
        Assert.Contains("$.entities[1].components['engine.circle2d'].radius", text);
        Assert.DoesNotContain(_folder, text);
        Assert.DoesNotContain("private-name", text);
        Assert.DoesNotContain("private-scene", text);
    }

    [Fact]
    public void LegacySceneNeedsFormatAndSyntaxErrorHasOneLocation()
    {
        string file = Path.Combine(_folder, "level.json");
        File.WriteAllText(file, """{"timeLimitSeconds":1,"speed":30,"entities":[]}""");
        var (code, result) = Invoke("validate", "--scene", file);
        Assert.Equal(2, code);
        Assert.Contains("format", result.GetProperty("error").GetString());
        File.WriteAllText(file, "{\n  \"format\":1,]");
        var malformed = Invoke("validate", "--scene", file);
        Assert.Equal(2, malformed.Code);
        Assert.Equal(1, malformed.Body.GetProperty("errorCount").GetInt32());
        var error = Assert.Single(malformed.Body.GetProperty("errors").EnumerateArray());
        Assert.Contains("line", error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("byte", error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void InvalidUnicodeInAnIdIsAnInputErrorWithALocation()
    {
        string file = Path.Combine(_folder, "level.json");
        File.WriteAllText(file, """
            {"format":1,"resources":{},"entities":[{"id":"\uD800","components":{}}]}
            """);
        var (code, result) = Invoke("validate", "--scene", file);
        Assert.Equal(2, code);
        var error = Assert.Single(result.GetProperty("errors").EnumerateArray());
        Assert.Contains("byte", error.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AgentCanDiscoverAndDraftAnIssueWithoutPublishingOrCopyingPrivateData()
    {
        var (helpCode, help) = Invoke("--help");
        Assert.Equal(0, helpCode);
        Assert.Contains("Chitos11/ai-only-game-engine/issues", help.GetProperty("support").GetProperty("form").GetString());
        string checks = Path.Combine(_folder, "private-name.json");
        string file = Path.Combine(_folder, "report.md");
        File.WriteAllText(checks, """[{"tick":56,"expect":{"collected":9}}]""");
        var args = new[] { "report", "--out", file, "--replay", Data("hit.json"), "--checks", checks };
        var (code, result) = Invoke(args);
        Assert.Equal(0, code);
        Assert.False(result.GetProperty("published").GetBoolean());
        var draft = File.ReadAllText(file);
        Assert.Contains("state.collected", draft);
        Assert.Contains("56", draft);
        Assert.Contains("Expected", draft);
        Assert.DoesNotContain(_folder, draft);
        Assert.DoesNotContain("private-name", draft);
        Assert.Equal(2, Invoke(args).Code);
    }

    [Fact]
    public void ReportOfInvalidSceneDoesNotCopyPathsOrExceptionText()
    {
        string path = Path.Combine(_folder, "invalid.md");
        Assert.Equal(0, Invoke("report", "--scene", Path.Combine(_folder, "secret.json"), "--out", path).Code);
        string draft = File.ReadAllText(path);
        Assert.Contains("FileNotFoundException", draft);
        Assert.DoesNotContain("secret.json", draft);
        Assert.DoesNotContain(_folder, draft);
    }

    [Fact]
    public void SaveSlotsRoundTripAndRejectWrongVersionAndDamagedFiles()
    {
        string path = Path.Combine(_folder, "saves", "progress.json");
        var slot = new SaveSlot<Move>(path, 1);
        Assert.False(slot.Exists);
        slot.Write(new Move(1, 0));
        slot.Write(new Move(-1, 1));
        Assert.Equal(new Move(-1, 1), slot.Read());
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        Assert.Throws<InvalidDataException>(() => new SaveSlot<Move>(path, 2).Read());
        File.WriteAllText(path, "{");
        Assert.Throws<InvalidDataException>(() => slot.Read());
        Assert.Equal("{", File.ReadAllText(path));
    }
}
