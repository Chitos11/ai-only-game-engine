using System.Text.Json.Nodes;
using Engine.Cli;
using Starter;

namespace Engine.Tests;

public sealed class SoundTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();
    private string Folder => Path.Combine(_root.FullName, "data");
    private string Manifest => Path.Combine(Folder, "sounds.json");
    private const string Valid = """{"format":1,"sounds":{"a":"pickup.wav","b":"pickup.wav"}}""";

    public SoundTests()
    {
        Directory.CreateDirectory(Folder);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"), Path.Combine(Folder, "pickup.wav"));
        File.WriteAllText(Manifest, Valid);
    }

    public void Dispose() => _root.Delete(true);

    private GameCli<Demo, Input> Game(SoundRule<Demo>? rule = null, bool enabled = true) => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        Inspect = (game, id) => game.Snapshot(id),
        Sounds = enabled ? new SoundProfile<Demo, Input>(Manifest, ["a", "b"], _ => rule ?? Emit) : null,
        Play = (_, _) => throw new Exception("Invalid sound data must fail before opening the window")
    };

    private static void Emit(Demo game, Action<string> emit)
    {
        if (game.Tick % 2 == 0) return;
        emit("b");
        emit("a");
        emit("a");
    }

    private static JsonNode Run(GameCli<Demo, Input> cli, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = cli.Run(args, output, error);
        Assert.True(expected == code, $"Expected {expected}, got {code}: {output}{error}");
        return JsonNode.Parse((string.IsNullOrEmpty(output.ToString()) ? error : output).ToString())!;
    }

    private string Write(string json)
    {
        string file = Path.Combine(Folder, "checks.json");
        File.WriteAllText(file, json);
        return file;
    }

    [Fact]
    public void OrderCountsAndPagesUseCompletedTicksAndKeepDuplicates()
    {
        var game = Game();
        var row = Run(game, 0, "sound", "--ticks", "3");
        Assert.Equal(6, (int)row["total"]!);
        Assert.Equal(4, (int)row["counts"]!["a"]!);
        Assert.Equal(2, (int)row["counts"]!["b"]!);
        Assert.Equal(new[] { "1:b", "1:a", "1:a", "3:b", "3:a", "3:a" },
            row["sounds"]!.AsArray().Select(s => $"{s!["tick"]}:{s["name"]}"));
        var page = Run(game, 0, "sound", "--ticks", "3", "--name", "a", "--from", "1", "--limit", "2");
        Assert.Equal(6, (int)page["total"]!);
        Assert.Equal(4, (int)page["matched"]!);
        Assert.Equal(1, (int)page["remaining"]!);
        Assert.Equal("--from 3 --limit 2", (string?)page["next"]);
        Assert.Equal(new[] { 1, 3 }, page["sounds"]!.AsArray().Select(s => (int)s!["tick"]!));
        Assert.Empty(Run(game, 0, "sound", "--ticks", "0")["sounds"]!.AsArray());
        Run(game, 2, "sound", "--from", "-1");
        Run(game, 2, "sound", "--limit", "0");
        Run(game, 2, "sound", "--name", "typo");
        var schema = Run(game, 0, "describe");
        Assert.NotNull(schema["sounds"]!["properties"]!["sounds"]);
        Assert.NotNull(schema["checks"]!["items"]!["properties"]!["sound"]);
    }

    [Fact]
    public void ChecksUseCumulativeCountsAndReportLastTick()
    {
        const string checks = """
            [{"tick":0,"sound":[{"name":"b","count":0}]},
             {"tick":1,"expect":{"x":0},"sound":[{"name":"a","count":2}]},
             {"tick":4,"sound":[{"name":"a","count":4},{"name":"b","count":2}]}]
            """;
        var game = Game();
        Run(game, 0, "verify", "--checks", Write(checks));
        var failure = Run(game, 1, "verify", "--checks", Write(checks.Replace("count\":4", "count\":5")));
        Assert.Equal("sound[0].count", (string?)failure["path"]);
        Assert.Equal(4, (int)failure["actual"]!);
        Assert.Equal(3, (int)failure["lastTick"]!);
        var suite = """[{"name":"one","inputs":[{"ticks":4,"input":{"right":false}}],"observe":[1,2],"checks":CHECKS}]""";
        Run(game, 0, "verify", "--cases", Write(suite.Replace("CHECKS", checks)));
        var error = Run(game, 2, "verify", "--cases", Write(suite.Replace("CHECKS", checks.Replace("\"b\"", "\"bad\""))));
        Assert.StartsWith("$[0].checks[0].sound[0].name", error["error"]!.ToString());
    }

    [Theory]
    [InlineData("[]", "")]
    [InlineData("null", "")]
    [InlineData("[null]", "[0]")]
    [InlineData("""[{"name":"typo","count":1}]""", "[0].name")]
    [InlineData("""[{"name":" ","count":0}]""", "[0].name")]
    [InlineData("""[{"name":"a","count":-1}]""", "[0].count")]
    [InlineData("""[{"name":"a","count":null}]""", "[0].count")]
    [InlineData("""[{"name":"a"}]""", "[0].count")]
    [InlineData("""[{"name":"a","count":0,"extra":true}]""", "[0].extra")]
    public void InvalidSoundChecksPointToTheField(string conditions, string suffix)
    {
        var row = Run(Game(), 2, "verify", "--checks", Write("[{\"tick\":0,\"sound\":" + conditions + "}]"));
        Assert.StartsWith("$[0].sound" + suffix, row["error"]!.ToString());
    }

    [Fact]
    public void GameWithoutSoundsRetainsItsCommandsAndRejectsSoundChecks()
    {
        File.Delete(Manifest);
        var game = Game(enabled: false);
        Run(game, 0, "validate");
        Assert.Null(Run(game, 0, "--help")["commands"]!["sound"]);
        Assert.Null(Run(game, 0, "describe")["sounds"]);
        Run(game, 2, "sound");
        var row = Run(game, 2, "verify", "--checks",
            Write("""[{"tick":0,"sound":[{"name":"a","count":0}]}]"""));
        Assert.StartsWith("$[0].sound", row["error"]!.ToString());
    }

    [Theory]
    [InlineData("1,", "2,", "$.format")]
    [InlineData("\"format\":1,", "\"volume\":1,", "$.volume")]
    [InlineData("\"b\":", "\"a\":", "$.sounds.a")]
    [InlineData(",\"b\":\"pickup.wav\"", "", "$.sounds.b")]
    [InlineData("pickup.wav", "missing.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "Pickup.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "text.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "fake.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "../outside.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "..\\\\outside.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "/absolute.wav", "$.sounds.a")]
    [InlineData("pickup.wav", "C:/outside.wav", "$.sounds.a")]
    public void InvalidManifestPreventsPlay(string before, string after, string location)
    {
        File.Copy(Path.Combine(Folder, "pickup.wav"), Path.Combine(_root.FullName, "outside.wav"));
        File.WriteAllText(Path.Combine(Folder, "text.wav"), "invalid");
        File.WriteAllBytes(Path.Combine(Folder, "fake.wav"), "RIFF0000WAVE"u8.ToArray());
        File.WriteAllText(Manifest, Valid.Replace(before, after));
        foreach (string command in new[] { "validate", "play", "sound" })
            Assert.StartsWith(location + ":", Run(Game(), 2, command)["error"]!.ToString());
    }

    [Fact]
    public void CliRejectsAMutationBetweenCheckpointsAtTheEmittingTick()
    {
        var cli = Game((game, emit) =>
        {
            if (game.Tick != 18) return;
            emit("a");
            game.World.Read<Position>()[0].X++;
        });
        const string checks = """[{"tick":60,"expect":{"x":1},"sound":[{"name":"a","count":1}]}]""";
        const string suite = """[{"name":"pickup","inputs":[{"ticks":60,"input":{"right":false}}],"checks":CHECKS}]""";

        static void AssertFailure(JsonNode row)
        {
            Assert.Equal(18, (int)row["tick"]!);
            Assert.Equal("sound", (string?)row["phase"]);
            Assert.Contains("state", row["error"]!.ToString());
        }

        AssertFailure(Run(cli, 3, "sound", "--ticks", "60"));
        AssertFailure(Run(cli, 3, "verify", "--checks", Write(checks)));
        var batch = Run(cli, 3, "verify", "--cases", Write(suite.Replace("CHECKS", checks)));
        AssertFailure(batch["results"]![0]!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UnknownEmissionsAndStateChangesAreGameFailures(bool typo)
    {
        var cli = Game((game, emit) =>
        {
            if (typo) emit("not-registered");
            else game.World.Read<Position>()[0].X++;
        });
        var row = Run(cli, 3, "sound", "--ticks", "1");
        Assert.Equal("sound", (string?)row["phase"]);
        Assert.Equal(1, (int)row["tick"]!);
        Assert.Contains(typo ? "not-registered" : "state", row["error"]!.ToString());
        var checks = Write("""[{"tick":1,"sound":[{"name":"a","count":0}]}]""");
        Assert.Equal("sound", (string?)Run(cli, 3, "verify", "--checks", checks)["phase"]);
        Run(cli, 0, "verify", "--checks", Write("""[{"tick":1,"expect":{"x":0}}]"""));
    }
}
