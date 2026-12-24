using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Relay;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public sealed partial class TraceTests
{
    [Theory]
    [InlineData("win.json", 535)]
    [InlineData("hit.json", 56)]
    public void RelayTrace(string replay, int end) =>
        CheckSample<RelayGame, Move>("data", RelayGame.Load, RelayGame.RegisterComponents,
            replay, end, 0, "engine.circle2d", "position", 113);

    [Theory]
    [InlineData("win.json", 410)]
    [InlineData("fall.json", 103)]
    public void SunpostTrace(string replay, int end) =>
        CheckSample<CourierGame, Control>("sunpost", CourierGame.Load, CourierGame.RegisterComponents,
            replay, end, 1, "sunpost.postbox", "position", 871);

    [Theory]
    [InlineData("win.json", 380)]
    [InlineData("fall.json", 87)]
    public void SkywayTrace(string replay, int end) =>
        CheckSample<SkyGame, Drive>("skyway", SkyGame.Load, SkyGame.RegisterComponents,
            replay, end, 1, "skyway.gate", "position", 1);

    private void CheckSample<TGame, TInput>(string folder, Func<string, TGame> load, Action<ComponentRegistry> register,
        string replay, int end, int index, string name, string member, int newX)
        where TGame : Simulation<TInput> where TInput : struct
    {
        string scene = Path.Combine(AppContext.BaseDirectory, folder, "level.json");
        string input = Path.Combine(AppContext.BaseDirectory, folder, replay);
        var cli = new GameCli<TGame, TInput>
        {
            DefaultScene = scene, Load = load, RegisterComponents = register,
            Inspect = (_, _) => throw new InvalidOperationException()
        };
        foreach (string path in new[] { Before, After })
            Invoke(cli, 0, "trace", "--replay", input, "--out", path);
        Assert.Equal(File.ReadAllBytes(Before), File.ReadAllBytes(After));
        var live = Invoke(cli, 0, "diff", "--before", Before, "--replay", input);
        Assert.Equal(end + 1, live["comparedTicks"]!.GetValue<int>());
        var game = load(scene);
        using var steps = GameJson.Read<Segment<TInput>[]>(input)
            .SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).GetEnumerator();
        using var lines = File.ReadLines(Before).GetEnumerator();
        Assert.True(lines.MoveNext());
        for (int tick = 0; tick <= end; tick++)
        {
            Assert.True(lines.MoveNext());
            using var line = JsonDocument.Parse(lines.Current);
            var frame = line.RootElement;
            if (tick != 0)
            {
                Assert.True(steps.MoveNext());
                Assert.Equal(GameJson.Write(steps.Current), frame.GetProperty("input").GetRawText());
                game.Step(steps.Current);
            }
            Assert.Equal(tick, frame.GetProperty("tick").GetInt64());
            var state = game.Components.Inspect(game.World);
            Assert.Equal(GameJson.Write(state.Entities), frame.GetProperty("entities").GetRawText());
            Assert.Equal(GameJson.Write(state.Resources), frame.GetProperty("resources").GetRawText());
            Assert.Equal(game.StateHash(), frame.GetProperty("hash").GetString());
        }
        Assert.True(game.Finished);
        Assert.True(lines.MoveNext());
        Assert.Equal("finished", JsonNode.Parse(lines.Current)!["reason"]!.ToString());
        Assert.False(lines.MoveNext());

        var data = JsonNode.Parse(File.ReadAllText(scene))!;
        var entity = data["entities"]![index]!;
        entity["components"]![name]![member]!["x"] = newX;
        string edited = Path.Combine(_dir, "edited.json");
        File.WriteAllText(edited, data.ToJsonString());
        var result = Invoke(cli, 1, "diff", "--before", Before, "--replay", input, "--scene", edited);
        Assert.Equal(0, result["tick"]!.GetValue<int>());
        Assert.NotNull(result["conditions"]!["sceneHash"]);
        var change = OnlyChange(result);
        Assert.Equal(entity["id"]!.ToString(), change["entity"]!.ToString());
        Assert.Equal(name, change["component"]!.ToString());
        Assert.Equal(member + ".x", change["path"]!.ToString());
        Assert.Equal(newX, change["after"]!.GetValue<int>());
    }
}
