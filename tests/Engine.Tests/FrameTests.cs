using System.Drawing;
using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.Rendering;
using Starter;

namespace Engine.Tests;

public sealed class FrameTests
{
    private static GameCli<Demo, Input> Game(Action<Demo, Frame2D> draw) => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = (game, frame) => { frame.Begin(100, 100); draw(game, frame); }
    };

    private static JsonElement Call(GameCli<Demo, Input> cli, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(expected, cli.Run(args, output, error));
        string line = (expected == 0 ? output : error).ToString();
        Assert.Single(line.TrimEnd().Split('\n'));
        using var json = JsonDocument.Parse(line);
        return json.RootElement.Clone();
    }

    [Fact]
    public void PickingUsesGeometryNestedTransformsAndClipsInTopmostOrder()
    {
        var cli = Game((_, f) =>
        {
            f.Rectangle(new(0, 0, 100, 100), Color.Black);
            using (f.Group("player", "diamond"))
            using (f.Clip(new(0, 0, 55, 100)))
            using (f.Translate(50, 50))
            using (f.Rotate(45))
            {
                f.Rectangle(new(-10, -10, 20, 20), Color.Red);
                using (f.Clip(new(-3, -3, 6, 6)))
                    f.Ellipse(new(-5, -5, 10, 10), Color.Blue);
            }
            using (f.Group(name: "triangle"))
                f.Polygon(Color.Green, new(0, 0), new(0, 20), new(20, 0));
        });
        int[] At(string point) => Call(cli, 0, "frame", "--at", point).GetProperty("commands")
            .EnumerateArray().Select(c => c.GetProperty("index").GetInt32()).ToArray();
        Assert.Equal([2, 1, 0], At("50,50"));
        Assert.Equal([1, 0], At("46,48"));
        Assert.Equal([0], At("57,50")); // Clipped despite being inside the diamond.
        Assert.Equal([0], At("38,38")); // Inside its screen bounds only.
        Assert.Equal([3, 0], At("5,5"));
        Assert.Equal([0], At("15,15"));
        Assert.Empty(At("-1,1"));
        var selected = Call(cli, 0, "frame", "--entity", "player", "--name", "diamond");
        Assert.Equal(2, selected.GetProperty("matched").GetInt32());
        Assert.Equal(4, selected.GetProperty("total").GetInt32());
        Assert.True(selected.GetProperty("hashChecked").GetBoolean());
        foreach (var command in selected.GetProperty("commands").EnumerateArray())
            Assert.Equal("player", command.GetProperty("entity").GetString());
    }

    [Fact]
    public void VisibilityAndPointQueriesRespectHolesClippingDashesAndArcAngles()
    {
        var cli = Game((_, f) =>
        {
            f.Rectangle(new(110, 25, 4, 5), Color.Red);
            using (f.Clip(new(18, 18, 2, 2)))
            {
                f.Polygon(Color.Blue, new(0, 0), new(0, 20), new(20, 0));
                f.Ellipse(new(0, 0, 20, 20), Color.Blue);
            }
            f.Ellipse(new(10, 10, 20, 20), Color.Red, 2);
            f.Arc(new(10, 10, 20, 20), 0, 90, Color.Blue, 2);
            f.Lines(Color.White, 2, [new(0, 40), new(50, 40)], [2, 2]);
            f.Rectangle(new(0, 0, 100, 100), Color.Black);
        });
        var visible = Call(cli, 0, "frame").GetProperty("commands").EnumerateArray()
            .Select(c => c.GetProperty("visible").GetBoolean()).ToArray();
        Assert.Equal([false, false, false, true, true, true, true], visible);
        int[] At(string p) => Call(cli, 0, "frame", "--at", p).GetProperty("commands")
            .EnumerateArray().Select(c => c.GetProperty("index").GetInt32()).ToArray();
        Assert.Equal([6], At("20,20"));
        Assert.Equal([6, 4, 3], At("27,27"));
        Assert.Equal([6, 3], At("13,13"));
        Assert.Equal([6, 5], At("2,40"));
        Assert.Equal([6], At("6,40"));
    }

    [Fact]
    public void PagingIsAppliedAfterFilteringAndPreservesOriginalIndices()
    {
        var game = Game((_, f) =>
        {
            f.Text("hi", new(0, 0, 50, 20), "Arial", 12, Color.Black);
            using (f.Group("player", "icons"))
                for (int i = 0; i < 105; ++i)
                    f.Sprite("sheet", new(4, 8, 16, 12), new(0, 0, 50, 20), flipX: true, tint: Color.FromArgb(123, 1, 2, 3));
        });
        foreach (string command in new[] { "help", "describe" })
            Assert.True(Call(game, 0, command).GetProperty("commands").TryGetProperty("frame", out _));
        var page = Call(game, 0, "frame");
        Assert.Equal(100, page.GetProperty("commands").GetArrayLength());
        Assert.Equal(6, page.GetProperty("remaining").GetInt32());
        Assert.Contains("--from 100", page.GetProperty("next").GetString());
        Assert.True(page.GetProperty("commands")[0].GetProperty("referenceBoxOnly").GetBoolean());
        var last = Call(game, 0, "frame", "--at", "10,10", "--name", "icons", "--from", "104", "--limit", "1");
        var sprite = last.GetProperty("commands")[0];
        Assert.Equal(1, sprite.GetProperty("index").GetInt32());
        Assert.True(sprite.GetProperty("ignoresTransparentPixels").GetBoolean());
        Assert.Equal("#7B010203", sprite.GetProperty("color").GetString());
        Assert.Equal(0, last.GetProperty("remaining").GetInt32());
        Call(game, 2, "frame", "--limit", "0");
        Call(game, 2, "frame", "--from", "-1");
        Call(game, 2, "frame", "--at", "NaN,3");
        Call(game, 2, "frame", "--at", "4,2,4");
        Call(game, 2, "frame", "--entity", "missing");
    }

    [Fact]
    public void ClipCoordinatesRemainFixedWhenTheChildTransformChanges()
    {
        var cli = Game((_, f) =>
        {
            using var translated = f.Translate(40, 40);
            using var rotated = f.Rotate(45);
            using var clip = f.Clip(new(-5, -5, 10, 10));
            using var mirrored = f.Transform(Matrix3x2.CreateScale(-1, 1));
            f.Rectangle(new(-20, -20, 40, 40), Color.Red);
            using (f.Translate(40, 40))
                f.Sprite("sheet", new(0, 0, 4, 4), new(0, 0, 4, 4));
        });
        var commands = Call(cli, 0, "frame").GetProperty("commands");
        Assert.True(commands[0].GetProperty("visible").GetBoolean());
        Assert.False(commands[1].GetProperty("visible").GetBoolean());
        Assert.Equal(1, Call(cli, 0, "frame", "--at", "46,40").GetProperty("matched").GetInt32());
        Assert.Equal(0, Call(cli, 0, "frame", "--at", "46,46").GetProperty("matched").GetInt32());
    }

    [Fact]
    public void DrawCannotChangeSimulation()
    {
        var failure = Call(Game((game, _) => game.World.Read<Position>()[0].X++), 3, "frame");
        Assert.Equal("frame", failure.GetProperty("phase").GetString());
        Assert.Contains("state", failure.GetProperty("error").GetString());
    }

    private sealed class Legacy : Simulation<int>
    {
        public Legacy() : base(60) => World.Spawn("actor").Add(new object());
        protected override void Update(int input) { }
    }

    [Fact]
    public void UnsupportedSnapshotsAreExplicit()
    {
        var cli = new GameCli<Legacy, int>
        {
            DefaultScene = "none", Load = _ => new(), Inspect = (_, _) => new { },
            DrawFrame = (_, f) => f.Begin(10, 10)
        };
        using var writer = new StringWriter();
        Assert.Equal(0, cli.Run(["frame"], writer));
        Assert.False(JsonDocument.Parse(writer.ToString()).RootElement.GetProperty("hashChecked").GetBoolean());
    }

    [Fact]
    public void DiagnosticsIncludeTheCommandIndexAndOffendingField()
    {
        void Reject(string field, Action<Frame2D> draw)
        {
            var result = Call(Game((_, f) =>
            {
                f.Rectangle(new(1, 1, 1, 1), Color.Black);
                draw(f);
            }), 3, "frame");
            string message = result.GetProperty("error").GetString()!;
            Assert.Contains("command 1", message);
            Assert.Contains(field, message);
        }
        Reject("width", f => f.Rectangle(new(1, 1, -3, 1), Color.Black));
        Reject("height", f => f.Ellipse(new(1, 1, 1, float.PositiveInfinity), Color.Black));
        Reject("x", f => f.Rectangle(new(float.NaN, 0, 1, 1), Color.Black));
        Reject("points", f => f.Polygon(Color.Red, new(0, 1), new(1, 1), new(float.NaN, 2)));
        Reject("source", f => f.Sprite("bad", new(0, 0, -3, 1), new(0, 0, 3, 3)));
        Reject("entity", f =>
        {
            using (f.Group("missing")) f.Rectangle(new(1, 1, 10, 10), Color.Blue);
        });
        Reject("transform", f => f.Transform(Matrix3x2.CreateTranslation(float.NaN, 0)));
        Reject("transform", f => f.Translate(4, 5));
        Reject("size", f => f.Text("test", new(0, 0, 4, 4), "Arial", float.NaN, Color.White));
        Reject("dashes", f => f.Lines(Color.Blue, 1, [new(0, 1), new(3, 4)], [1, float.NaN]));
        Reject("sweep", f => f.Arc(new(0, 0, 4, 4), 0, float.PositiveInfinity, Color.Red, 1));
        Reject("clip", f => f.Clip(new(0, 0, 1, 1)));
    }

    [Fact]
    public void ReusingAFrameClearsDataAndScopes()
    {
        var frame = new Frame2D();
        frame.Begin(20, 30);
        using (frame.Group("old")) frame.Rectangle(new(1, 2, 3, 4), Color.Red);
        frame.End();
        frame.Begin(30, 40);
        frame.Sprite("atlas", new(0, 0, 8, 8), new(1, 2, 10, 10));
        frame.End();
        Assert.Equal(1, frame.Count);
        Assert.Null(frame[0].Entity);
        Assert.Equal(30, frame.Width);
    }
}
