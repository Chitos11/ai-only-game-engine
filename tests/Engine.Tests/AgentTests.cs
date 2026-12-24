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
            SceneType = typeof(Level),
            RegisterComponents = RelayGame.RegisterComponents,
            Load = file => new RelayGame(GameJson.Read<Level>(file)),
            Inspect = (game, id) => game.Snapshot(id)
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = cli.Run(args, output, error);
        using var json = JsonDocument.Parse(code == 2 ? error.ToString() : output.ToString());
        return (code, json.RootElement.Clone());
    }

    [Fact]
    public void DescribeExposesRealInputAndLevelFields()
    {
        var (code, body) = Invoke("describe");
        Assert.Equal(0, code);
        Assert.True(body.GetProperty("scene").GetProperty("properties").TryGetProperty("speed", out _));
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
