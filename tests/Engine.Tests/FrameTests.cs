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
    private static GameCli<Demo, Input> Game(Action<Demo, Frame2D> draw, int size = 100) => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = (game, frame) => { frame.Begin(size, size); draw(game, frame); }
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
        var visible = Call(cli, 0, "frame", "--detail", "true").GetProperty("commands").EnumerateArray()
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
        var page = Call(game, 0, "frame", "--detail", "true");
        Assert.Equal(100, page.GetProperty("commands").GetArrayLength());
        Assert.Equal(6, page.GetProperty("remaining").GetInt32());
        Assert.Contains("--from 100", page.GetProperty("next").GetString());
        Assert.True(page.GetProperty("commands")[0].GetProperty("referenceBoxOnly").GetBoolean());
        var last = Call(game, 0, "frame", "--detail", "true", "--at", "10,10", "--name", "icons", "--from", "104", "--limit", "1");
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
        var commands = Call(cli, 0, "frame", "--detail", "true").GetProperty("commands");
        Assert.True(commands[0].GetProperty("visible").GetBoolean());
        Assert.False(commands[1].GetProperty("visible").GetBoolean());
        Assert.Equal(1, Call(cli, 0, "frame", "--at", "46,40").GetProperty("matched").GetInt32());
        Assert.Equal(0, Call(cli, 0, "frame", "--at", "46,46").GetProperty("matched").GetInt32());
    }

    [Fact]
    public void CompactCommandsOmitDefaultsAndDetailsRemainAvailable()
    {
        var cli = Game((_, f) =>
        {
            f.Rectangle(new(0, 0, 5, 5), Color.Red);
            f.Ellipse(new(101, 10, 5, 5), Color.Blue);
            using var group = f.Group("player", "label");
            f.Text("Start", new(1, 1, 10, 10), "Arial", 12, Color.Black);
            f.Sprite("hero", new(0, 0, 16, 16), new(1, 1, 16, 16));
        });
        var page = Call(cli, 0, "frame").GetProperty("commands");
        Assert.Equal(new[] { "index", "kind", "bounds", "color" }, page[0].EnumerateObject().Select(p => p.Name));
        Assert.False(page[1].GetProperty("visible").GetBoolean());
        Assert.Equal("Start", page[2].GetProperty("text").GetString());
        Assert.Equal("label", page[2].GetProperty("name").GetString());
        Assert.Equal("player", page[2].GetProperty("entity").GetString());
        Assert.False(page[2].TryGetProperty("font", out _));
        Assert.Equal("hero", page[3].GetProperty("image").GetString());
        Assert.Equal(page.GetRawText(), Call(cli, 0, "frame", "--detail", "false").GetProperty("commands").GetRawText());
        var detail = Call(cli, 0, "frame", "--detail", "true").GetProperty("commands");
        Assert.True(detail[0].GetProperty("visible").GetBoolean());
        Assert.Equal("Arial", detail[2].GetProperty("font").GetString());
        Assert.Equal(6, detail[3].GetProperty("transform").GetArrayLength());
        Assert.Contains("visible", Call(cli, 0, "describe").GetProperty("frame").GetRawText());
        Call(cli, 2, "frame", "--detail", "sometimes");
    }

    [Theory]
    [InlineData(false, "15,20")]
    [InlineData(true, "999.961923,8.7265355")]
    public void CrossedPolygonAndSubdegreeArcAreVisibleWherePicked(bool arc, string point)
    {
        var cli = Game((_, f) =>
        {
            if (arc)
            {
                using var clip = f.Clip(new(999.941923f, 8.7255355f, .04f, .002f));
                f.Arc(new(-1000, -1000, 2000, 2000), 0, 1, Color.Red, .02f);
            }
            else f.Polygon(Color.Red, new(10, 10), new(50, 50), new(50, 10), new(10, 50));
        }, 1200);
        Assert.Equal(1, Call(cli, 0, "frame", "--at", point).GetProperty("matched").GetInt32());
        var row = Call(cli, 0, "frame").GetProperty("commands")[0];
        Assert.True(!row.TryGetProperty("visible", out var visible) || visible.GetBoolean());
        if (!arc) Assert.Equal(0, Call(cli, 0, "frame", "--at", "30,15").GetProperty("matched").GetInt32());
    }

    [Fact]
    public void OddEvenFillExcludesCancelledContoursAndEmptyClips()
    {
        var frame = new Frame2D();
        frame.Begin(100, 100);
        frame.Polygon(Color.Blue, new(1, 1), new(20, 1), new(20, 20), new(1, 20),
            new(1, 1), new(20, 1), new(20, 20), new(1, 20));
        using (frame.Clip(new(28, 12, 3, 3)))
            frame.Polygon(Color.Blue, new(10, 10), new(50, 50), new(50, 10), new(10, 50));
        frame.End();
        Assert.False(frame[0].Covers(new(5, 6)));
        Assert.False(frame[0].Visible(100, 100));
        Assert.False(frame[1].Visible(100, 100));
    }

    [Fact]
    public void EveryShapePickedInsideTheViewportIsVisible()
    {
        var random = new Random(78419);
        var frame = new Frame2D();
        var seen = new HashSet<Shape>();
        for (int i = 0; i < 600; ++i)
        {
            frame.Begin(100, 100);
            float w = random.Next(4, 51), h = random.Next(4, 51);
            var box = new RectangleF(-w / 2, -h / 2, w, h);
            using (frame.Clip(new(random.Next(0, 25), random.Next(0, 25), 75, 75)))
            using (frame.Translate(random.Next(0, 100), random.Next(0, 100)))
            using (frame.Rotate(i % 4 == 0 ? 90 : random.NextSingle() * 360))
            using (frame.Transform(Matrix3x2.CreateScale(i % 2 == 0 ? -1 : 1, i % 3 == 0 ? -1 : 1)))
            using (frame.Clip(i % 4 == 0 ? new(-w, -h, w * 2, h * 2) : new(-w, -h, w * 1.4f, h * 1.6f)))
            {
                frame.Rectangle(box, Color.Red, i % 2);
                frame.Polygon(Color.Blue, new(-w, -h), new(w, h), new(w, -h), new(-w, h));
                frame.Lines(Color.Blue, 3, [new(-w, -h), new(w, h), new(w, -h)], [2, 1]);
                frame.Ellipse(box, Color.Blue, i % 2 == 0 ? 2 : 0);
                frame.Arc(box, random.Next(-360, 360), random.Next(-330, 330), Color.Red, 3);
                frame.Sprite("sheet", box, box, flipX: true);
                frame.Text("text", box, "Arial", 12, Color.Red);
                frame.LinearGradient(box, Color.Blue, Color.Red, 40);
                frame.RadialGradient(box, Color.Blue, Color.Red);
            }
            frame.End();
            for (int j = 0; j < frame.Count; j++)
            {
                var c = frame[j];
                for (int k = 0; k < 60; ++k)
                {
                    var point = new Vector2(random.NextSingle() * 100, random.NextSingle() * 100);
                    if (!c.Covers(point)) continue;
                    seen.Add(c.Kind);
                    Assert.True(c.Visible(frame.Width, frame.Height), $"{i} {c.Kind} at {point}");
                    break;
                }
            }
        }
        Assert.Equal(Enum.GetValues<Shape>().Length, seen.Count);
    }

    [Fact]
    public void EmptyShapesNeverCoverAPointOrAppearVisible()
    {
        var f = new Frame2D();
        f.Begin(100, 100);
        EmptyShapes.Record(f, 0);
        EmptyShapes.Record(f, 1);
        f.End();
        Assert.Equal(Enum.GetValues<Shape>().Length, Enumerable.Range(0, f.Count).Select(i => f[i].Kind).Distinct().Count());
        for (int i = 0; i < f.Count; ++i)
        {
            Assert.False(f[i].Visible(100, 100), $"{f[i].Kind}");
            Assert.False(f[i].Covers(new(5, 5)), $"{f[i].Kind}");
        }
    }

    [Fact]
    public void DetailedStylesAreInheritedLocallyAndGradientStopsAreOwned()
    {
        var cli = Game((_, f) =>
        {
            using (f.Group(smooth: false, pixelated: true))
            {
                GradientStop[] stops = [new(0, Color.Green), new(.35f, Color.Red), new(1, Color.Blue)];
                using (f.Translate(2, 3))
                using (f.Group(smooth: true))
                    f.LinearGradient(new(0, 0, 10, 10), 20, stops);
                stops[1] = new(.7f, Color.Black);
                f.Sprite("art", new(0, 0, 5, 5), new(1, 1, 10, 10));
            }
            f.Rectangle(new(1, 1, 2, 2), Color.White);
        });
        var rows = Call(cli, 0, "frame", "--detail", "true").GetProperty("commands");
        Assert.True(rows[0].GetProperty("smooth").GetBoolean());
        Assert.True(rows[0].GetProperty("pixelated").GetBoolean());
        Assert.Equal(.35f, rows[0].GetProperty("stops")[1].GetProperty("position").GetSingle());
        Assert.Equal("#FFFF0000", rows[0].GetProperty("stops")[1].GetProperty("color").GetString());
        Assert.False(rows[1].GetProperty("smooth").GetBoolean());
        Assert.False(rows[2].TryGetProperty("smooth", out _));
        Assert.False(rows[2].TryGetProperty("pixelated", out _));
        Call(Game((_, f) => f.LinearGradient(new(0, 0, 1, 1), 0,
            new(0, Color.Red), new(float.NaN, Color.Black), new(1, Color.Red))), 3, "frame");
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
