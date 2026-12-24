using System.Security.Cryptography;
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Relay;

namespace Engine.Tests;

public class RelayTests
{
    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name);

    private static readonly GameCli<RelayGame, Move> Cli = CreateCli();

    private static GameCli<RelayGame, Move> CreateCli(Action<RelayGame, Recording<Move>?>? play = null) => new()
    {
        DefaultScene = Data("level.json"),
        RegisterComponents = RelayGame.RegisterComponents,
        Load = path => new RelayGame(GameJson.Read<Level>(path)),
        Inspect = (game, id) => game.Snapshot(id),
        Play = play
    };

    private static string Execute(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = Cli.Run(args, output, error);
        Assert.True(code == 0, error.ToString());
        return output.ToString();
    }

    [Theory]
    [InlineData("win.json", "won", 535)]
    [InlineData("hit.json", "hit", 56)]
    public void ReplayIsRepeatableAndStopsAtFirstTerminalTick(string replay, string status, int tick)
    {
        string file = Data(replay);
        var json = Execute("run", "--replay", file);
        Assert.Equal(json, Execute("run", "--replay", file, "--ticks", "3000"));
        using var result = JsonDocument.Parse(json);
        var root = result.RootElement;
        var state = root.GetProperty("state");
        Assert.Equal(status, state.GetProperty("status").GetString());
        Assert.Equal(tick, root.GetProperty("tick").GetInt32());
        Assert.True(root.GetProperty("finished").GetBoolean());
        if (status == "won") Assert.Equal(6, state.GetProperty("collected").GetInt32());
        else Assert.Equal("west", state.GetProperty("hitBy").GetString());
    }

    [Fact]
    public void SnapshotCommandReportsTheHashOfTheExactNewFileAndExposesProgress()
    {
        using var description = JsonDocument.Parse(Execute("describe"));
        var resource = Assert.Single(description.RootElement.GetProperty("resources").EnumerateArray());
        Assert.Equal("relay.progress", resource.GetProperty("name").GetString());
        Assert.Equal(1, resource.GetProperty("version").GetInt32());
        Assert.True(resource.GetProperty("schema").GetProperty("properties").TryGetProperty("hitBy", out _));
        string[] replay = ["--scene", Data("level.json"), "--replay", Data("win.json"), "--ticks", "100"];
        using var inspected = JsonDocument.Parse(Execute(["inspect", .. replay]));
        var progress = inspected.RootElement.GetProperty("resources").GetProperty("relay.progress");
        Assert.Equal(1, progress.GetProperty("collected").GetInt32());
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        try
        {
            using var result = JsonDocument.Parse(Execute(["snapshot", .. replay, "--out", path]));
            byte[] saved = File.ReadAllBytes(path);
            Assert.Equal(100, result.RootElement.GetProperty("tick").GetInt32());
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(saved)), result.RootElement.GetProperty("hash").GetString());
            Assert.Equal(result.RootElement.GetRawText(), Execute(["snapshot", .. replay]).Trim());
            Assert.Equal(2, Cli.Run(["snapshot", "--out", path], TextWriter.Null, TextWriter.Null));
            Assert.Equal(saved, File.ReadAllBytes(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FailedShipReconnectionRollsBackTheWorldClockAndCache()
    {
        var game = new RelayGame(GameJson.Read<Level>(Data("level.json")));
        var snapshot = System.Text.Json.Nodes.JsonNode.Parse(game.SaveSnapshot())!;
        snapshot["entities"]![0]!["components"]!.AsObject().Remove("engine.circle2d");
        game.Step(new Move(1, 0));
        var ship = game.Ship;
        var world = game.World;
        string hash = game.StateHash();
        Assert.Throws<InvalidDataException>(() => game.RestoreSnapshot(JsonSerializer.SerializeToUtf8Bytes(snapshot)));
        Assert.Same(world, game.World);
        Assert.Same(ship, game.Ship);
        Assert.Equal(hash, game.StateHash());
    }

    [Fact]
    public void RewindRebindsTheShipAndRestoresCollectedNodesAndProgress()
    {
        var game = new RelayGame(GameJson.Read<Level>(Data("level.json")));
        var inputs = Inputs("win.json");
        foreach (var input in inputs.Take(100)) game.Step(input);
        var snapshot = game.SaveSnapshot();
        var original = game.Ship;
        var expected = inputs.Skip(100).Take(200).Select(move =>
        {
            game.Step(move);
            return game.StateHash();
        }).ToArray();
        Assert.True(game.Collected > 1);
        game.RestoreSnapshot(snapshot);
        Assert.Equal(1, game.Collected);
        Assert.True(game.World.Find("n1").Get<Actor>().Collected);
        Assert.NotSame(original, game.Ship);
        Assert.Same(game.World.Find("player").Get<Engine.TwoD.CircleBody2D>(), game.Ship);
        var start = game.Ship.Position;
        for (int i = 0; i < expected.Length; i++)
        {
            game.Step(inputs[100 + i]);
            Assert.Equal(expected[i], game.StateHash());
        }
        Assert.NotEqual(start, game.Ship.Position);
    }

    private static Move[] Inputs(string replay) => GameJson.Read<Segment<Move>[]>(Data(replay))
        .SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray();

    [Theory]
    [InlineData("win.json", 0)]
    [InlineData("win.json", 1)]
    [InlineData("win.json", 100)]
    [InlineData("win.json", 300)]
    [InlineData("win.json", 534)]
    [InlineData("hit.json", 0)]
    [InlineData("hit.json", 55)]
    public void RestoredInstanceMatchesEveryRemainingReplayHash(string replay, int tick)
    {
        var level = GameJson.Read<Level>(Data("level.json"));
        var reference = new RelayGame(level);
        var inputs = Inputs(replay);
        for (int i = 0; i < tick; i++) reference.Step(inputs[i]);
        var restored = new RelayGame(level);
        restored.RestoreSnapshot(reference.SaveSnapshot());
        Assert.Equal(tick, restored.Tick);
        Assert.Equal(reference.StateHash(), restored.StateHash());
        for (int i = tick; i < inputs.Length && !reference.Finished; i++)
        {
            reference.Step(inputs[i]);
            restored.Step(inputs[i]);
            Assert.Equal(reference.StateHash(), restored.StateHash());
        }
        Assert.Equal(replay == "win.json" ? 535 : 56, restored.Tick);
        Assert.True(restored.Finished);
        var terminal = new RelayGame(level);
        terminal.RestoreSnapshot(restored.SaveSnapshot());
        Assert.Equal(reference.Status, terminal.Status);
        Assert.Equal(reference.HitBy, terminal.HitBy);
        Assert.Equal(reference.StateHash(), terminal.StateHash());
    }

    [Fact]
    public void NonGameplayEntitiesCanShareTheWorldWithoutParticipatingInContacts()
    {
        var game = new RelayGame(GameJson.Read<Level>(Data("level.json")));
        game.World.Spawn("camera").Add("debug marker");
        game.Step(new(1, 0));
        Assert.Equal(116, game.Ship.Position.X);
        Assert.Equal(Outcome.Running, game.Status);
        Assert.DoesNotContain("camera", GameJson.Write(game.Snapshot(null)));
    }

    [Fact]
    public void InspectReadsPlayerComponentsAtTheRequestedTick()
    {
        using var result = JsonDocument.Parse(Execute("inspect", "--scene", Data("level.json"),
            "--replay", Data("hit.json"), "--ticks", "55", "--entity", "player"));
        var root = result.RootElement;
        Assert.Equal(55, root.GetProperty("tick").GetInt32());
        Assert.Empty(root.GetProperty("unregistered").EnumerateArray());
        var player = Assert.Single(root.GetProperty("entities").EnumerateArray());
        Assert.Equal("player", player.GetProperty("id").GetString());
        var components = player.GetProperty("components");
        Assert.Equal("ship", components.GetProperty("relay.actor").GetProperty("kind").GetString());
        var position = components.GetProperty("engine.circle2d").GetProperty("position");
        Assert.Equal(332, position.GetProperty("x").GetSingle());
        Assert.Equal(280, position.GetProperty("y").GetSingle());
    }

    [Fact]
    public void SingleEntityCanBeInspectedAtTimeOfInterest()
    {
        using var result = JsonDocument.Parse(Execute("run", "--replay", Data("win.json"),
            "--ticks", "29", "--entity", "player"));
        var entity = Assert.Single(result.RootElement.GetProperty("state").GetProperty("entities").EnumerateArray());
        Assert.Equal("player", entity.GetProperty("id").GetString());
        Assert.Equal(224, entity.GetProperty("x").GetSingle());
        Assert.Equal(276, entity.GetProperty("y").GetSingle());
    }

    [Fact]
    public void ShortTimerExpiresAndFinishedWorldStaysFrozen()
    {
        var level = GameJson.Read<Level>(Data("level.json"));
        var game = new RelayGame(level with { TimeLimitSeconds = 1 });
        for (int i = 0; i < 60; i++) game.Step(default);
        Assert.Equal(Outcome.Timeout, game.Status);
        game.Step(new(1, 0));
        Assert.Equal(60, game.Tick);
        Assert.Equal(0, game.TicksLeft);
    }

    [Fact]
    public void ReturningDroneEventuallyHitsIdleShipInDefaultLevel()
    {
        var game = new RelayGame(GameJson.Read<Level>(Data("level.json")));
        for (int i = 0; i < 1800; i++) game.Step(default);
        Assert.Equal(Outcome.Hit, game.Status);
        Assert.Equal(772, game.Tick);
        Assert.Equal("lane", game.HitBy);
    }

    [Theory]
    [InlineData("run", "--entity", "missing")]
    [InlineData("run", "--ticks", "-5")]
    [InlineData("validate", "--scene", "file-that-does-not-exist.json")]
    [InlineData("run", "--unknown", "2")]
    [InlineData("snapshot", "--out", "invalid-extension.txt")]
    [InlineData("snapshot", "--entity", "player")]
    public void InvalidRequestsUseStructuredErrorsAndNonZeroExit(string command, string flag, string value)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, Cli.Run([command, flag, value], output, error));
        Assert.Empty(output.ToString());
        using var response = JsonDocument.Parse(error.ToString());
        Assert.False(response.RootElement.GetProperty("ok").GetBoolean());
        Assert.NotEmpty(response.RootElement.GetProperty("error").GetString()!);
    }

    [Fact]
    public void InvalidLevelIsRejectedBeforeSimulation()
    {
        var player = new Spawn("player", Kind.Ship, 112, 280);
        var outside = new Spawn("node", Kind.Node, -1, 150);
        Assert.Throws<InvalidDataException>(() => new RelayGame(new(30, 240, [player])));
        Assert.Throws<InvalidDataException>(() => new RelayGame(new(30, 240, [player, outside])));
        Assert.Throws<ArgumentException>(() => new RelayGame(new(30, 240, [player, player])));
    }

    [Theory]
    [InlineData("""[{"ticks":1}]""")]
    [InlineData("""[{"ticks":1,"input":{"x":1}}]""")]
    [InlineData("""[{"ticks":1,"input":{"x":2,"y":0}}]""")]
    [InlineData("""[{"ticks":0,"input":{"x":1,"y":0}}]""")]
    [InlineData("""[{"ticks":1,"ticks":2,"input":{"x":1,"y":0}}]""")]
    [InlineData("""[{"ticks":1,"input":{"x":1,"y":0,"z":0}}]""")]
    public void RejectsMalformedReplay(string content)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, content);
            Assert.Equal(2, Cli.Run(["validate", "--replay", path], TextWriter.Null, TextWriter.Null));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void RecordedInputsReproduceLastRoundAndNeverOverwriteAnExistingFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        var player = CreateCli((game, tape) =>
        {
            Assert.NotNull(tape);
            tape.Append(new(-1, 0));
            tape.Clear();
            for (int i = 0; i < 56; i++)
            {
                var input = new Move(1, 0);
                tape.Append(input);
                game.Step(input);
            }
            Assert.Equal(Outcome.Hit, game.Status);
        });
        try
        {
            Assert.Equal(0, player.Run(["play", "--record", path], TextWriter.Null, TextWriter.Null));
            Assert.Equal(2, player.Run(["play", "--record", path], TextWriter.Null, TextWriter.Null));
            var segment = Assert.Single(GameJson.Read<Segment<Move>[]>(path));
            Assert.Equal(56, segment.Ticks);
            Assert.Equal(Execute("run", "--replay", Data("hit.json")), Execute("run", "--replay", path));
        }
        finally { File.Delete(path); }
    }
}
