using Engine.Cli;
using Engine.Core;
using System.Text.Json;

namespace Engine.Tests;

public sealed class ExecutionTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("game-errors-").FullName;
    public void Dispose() => Directory.Delete(_temp, true);

    private sealed class FaultyGame : Simulation<int>
    {
        public FaultyGame() : base(60) { }
        protected override void Update(int input)
        {
            if (Tick == 2) throw new InvalidOperationException("private game detail\nfull message");
        }
    }

    private static GameCli<FaultyGame, int> Cli => new()
    {
        DefaultScene = "test",
        Load = _ => new FaultyGame(),
        Inspect = (game, _) => new { game.Tick },
        Play = (game, record) =>
        {
            foreach (var item in new[] { 7, 7, 8 })
            {
                record?.Append(item);
                game.Step(item);
            }
        }
    };

    private static JsonElement Failure(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(3, Cli.Run(args, output, error));
        Assert.Empty(output.ToString());
        var line = Assert.Single(error.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        using var doc = JsonDocument.Parse(line);
        var body = doc.RootElement;
        Assert.False(body.GetProperty("ok").GetBoolean());
        Assert.Equal(3, body.GetProperty("tick").GetInt64());
        Assert.Equal("InvalidOperationException", body.GetProperty("exception").GetString());
        Assert.Contains("full message", body.GetProperty("error").GetString());
        Assert.Contains("FaultyGame.Update", body.GetProperty("stackTrace").GetString());
        Assert.True(body.GetProperty("issueGuide").TryGetProperty("form", out _));
        return body.Clone();
    }

    [Fact]
    public void PlaySavesThroughTheFailingInputAndPreservesTheOriginalStack()
    {
        string path = Path.Combine(_temp, "failed.json");
        var error = Failure("play", "--record", path);
        Assert.True(error.GetProperty("recordingSaved").GetBoolean());
        var replay = Replay<int>.Read(path);
        Assert.Equal(2, replay.Format);
        Assert.Equal([new Segment<int>(2, 7), new Segment<int>(1, 8)], replay.Inputs);
        Assert.Equal(2, Cli.Run(["play", "--record", path], TextWriter.Null, TextWriter.Null));
        Failure("run", "--replay", path);
    }

    [Fact]
    public void UnexpectedSystemFailureReportsTheAttemptedTickEvenWithoutARecording()
    {
        Failure("run", "--ticks", "5");
        Failure("play");
        Assert.Equal(2, Cli.Run(["run", "--ticks", "wrong"], TextWriter.Null, TextWriter.Null));
    }

    [Fact]
    public void FailureWhileEnumeratingSnapshotStillUsesStructuredDiagnostics()
    {
        static IEnumerable<int> ReadState()
        {
            yield return 5;
            throw new InvalidOperationException("invalid game state");
        }
        var cli = new GameCli<FaultyGame, int>
        {
            DefaultScene = "demo", Load = _ => new(), Inspect = (_, _) => ReadState()
        };
        using var error = new StringWriter();
        Assert.Equal(3, cli.Run(["run", "--ticks", "2"], TextWriter.Null, error));
        using var doc = JsonDocument.Parse(error.ToString());
        Assert.Equal(2, doc.RootElement.GetProperty("tick").GetInt64());
        Assert.Equal("InvalidOperationException", doc.RootElement.GetProperty("exception").GetString());
    }

    [Fact]
    public void IssueDraftRetainsTickAndExceptionClassWithoutRuntimeDetails()
    {
        var path = Path.Combine(_temp, "issue.md");
        Assert.Equal(0, Cli.Run(["report", "--ticks", "5", "--out", path], TextWriter.Null, TextWriter.Null));
        var text = File.ReadAllText(path);
        Assert.Contains("Exit 3, tick 3", text);
        Assert.Contains("InvalidOperationException", text);
        Assert.DoesNotContain("private game", text);
        Assert.DoesNotContain("FaultyGame.Update", text);
    }
}
