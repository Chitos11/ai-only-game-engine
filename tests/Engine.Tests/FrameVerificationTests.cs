using System.Drawing;
using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Rendering;
using Starter;

namespace Engine.Tests;

public sealed class FrameVerificationTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory();
    public void Dispose() => _dir.Delete(true);

    private string Write(string json, string file = "checks.json")
    {
        string path = Path.Combine(_dir.FullName, file);
        File.WriteAllText(path, json);
        return path;
    }

    private static GameCli<Demo, Input> Game(Action<Demo, Frame2D>? draw) => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = draw
    };

    private static JsonNode Run(GameCli<Demo, Input> cli, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        int code = cli.Run(args, output, errors);
        Assert.True(code == expected, $"Expected {expected}, got {code}. {output}{errors}");
        return JsonNode.Parse(output.ToString().Length > 0 ? output.ToString() : errors.ToString())!;
    }

    private static void Draw(Demo game, Frame2D f)
    {
        f.Begin(100, 100);
        f.Rectangle(new(0, 0, 100, 100), Color.Black);
        using (f.Group("player", "tile"))
            f.Rectangle(new(0, 0, 10, 10), Color.White);
        using (f.Group(name: "score"))
        {
            using (f.Translate(40, 30))
            using (f.Rotate(90))
            using (f.Clip(new(0, 0, 4, 10)))
                f.Text("1 / 3", new(0, 0, 20, 10), "Arial", 10, Color.Red);
            f.Text("hidden", new(200, 200, 10, 10), "Arial", 10, Color.Red);
            f.Rectangle(new(500, 500, 0, 10), Color.Red);
        }
        f.Rectangle(new(0, 0, 2, 2), Color.Blue);
        using (f.Group("player", "tile"))
            f.Rectangle(new(10, 0, 5, 10), Color.White);
        using (f.Group(name: "overlay"))
            f.Rectangle(new(6, 0, 3, 10), Color.Blue);
        using (f.Group(name: "off"))
            f.Rectangle(new(-10, 0, 5, 5), Color.Blue);
    }

    [Fact]
    public void GroupsCombineNonAdjacentCommandsAndPageAfterFiltering()
    {
        var cli = Game(Draw);
        var result = Run(cli, 0, "frame", "--groups", "true");
        Assert.Null(result["commands"]);
        var groups = result["groups"]!.AsArray();
        Assert.Equal(5, groups.Count);
        Assert.Equal(2, (int)groups[0]!["count"]!);
        Assert.Null(groups[0]!["entity"]);
        Assert.Null(groups[0]!["name"]);
        Assert.Equal("player", (string?)groups[1]!["entity"]);
        Assert.Equal(15, (int)groups[1]!["bounds"]!["width"]!);
        Assert.Equal(3, (int)groups[2]!["count"]!);
        Assert.Equal(1, (int)groups[2]!["visibleCount"]!);
        Assert.Equal(30, (int)groups[2]!["bounds"]!["x"]!);
        Assert.Equal("1 / 3", (string?)groups[2]!["texts"]![0]);
        Assert.Equal(0, (int)groups[4]!["visibleCount"]!);
        Assert.Null(groups[4]!["bounds"]);
        var at = Run(cli, 0, "frame", "--groups", "true", "--at", "7,2", "--from", "1", "--limit", "1");
        Assert.Equal(3, (int)at["matched"]!);
        Assert.Equal(1, (int)at["remaining"]!);
        Assert.Equal("tile", (string?)at["groups"]![0]!["name"]);
        Assert.Equal(1, (int)at["groups"]![0]!["count"]!);
        var player = Run(cli, 0, "frame", "--groups", "true", "--entity", "player", "--name", "tile");
        Assert.Single(player["groups"]!.AsArray());
        Assert.Equal(2, (int)player["groups"]![0]!["count"]!);
        Run(cli, 2, "frame", "--groups", "true", "--detail", "true");
        Run(cli, 2, "frame", "--groups", "maybe");
    }

    [Fact]
    public void MixedChecksShareOneDrawingAndEntityOnlySelectsState()
    {
        int draws = 0;
        var cli = Game((game, f) => { draws++; Draw(game, f); });
        string path = Write("""
            [{"tick":0,"expect":{"x":0},"frame":[
              {"name":"score","visible":true,"text":"1 / 3","topAt":{"x":35,"y":32}},
              {"entity":"player","name":"tile","inside":{"x":0,"y":0,"width":15,"height":10}},
              {"name":"off","visible":false},{"name":"absent","visible":false}]},
             {"tick":1,"expect":{"won":false}},
             {"tick":2,"frame":[{"name":"score","visible":true,"inside":{"x":0,"y":0,"width":210,"height":210}}]}]
            """);
        var pass = Run(cli, 0, "verify", "--checks", path, "--entity", "player");
        Assert.Equal(3, (int)pass["checks"]!);
        Assert.Equal(2, draws);
        var describe = Run(cli, 0, "describe");
        var props = describe["checks"]!["items"]!["properties"]!["frame"]!["items"]!["properties"]!;
        foreach (string key in new[] { "entity", "name", "visible", "text", "inside", "topAt" })
            Assert.NotNull(props[key]);
        Assert.Contains("topAt", describe["cases"]!.ToJsonString());
    }

    [Fact]
    public void MismatchesShowVisibleTextUnclippedBoundsAndTheActualCover()
    {
        JsonNode Fail(string condition) => Run(Game(Draw), 1, "verify", "--checks",
            Write("""[{"tick":0,"frame":[{"name":"tile","visible":true},""" + condition + "]}]"));
        var text = Fail("""{"name":"score","text":"hidden"}""");
        Assert.Equal("frame[1].text", (string?)text["path"]);
        Assert.Equal("hidden", (string?)text["expected"]);
        Assert.Equal("1 / 3", (string?)Assert.Single(text["actual"]!.AsArray()));
        var visible = Fail("""{"name":"off","visible":true}""");
        Assert.Equal("frame[1].visible", (string?)visible["path"]);
        Assert.False((bool)visible["actual"]!);
        Assert.True((bool)Fail("""{"name":"tile","visible":false}""")["actual"]!);
        var box = Fail("""{"name":"score","inside":{"x":30,"y":30,"width":10,"height":4}}""");
        Assert.Equal("frame[1].inside", (string?)box["path"]);
        Assert.Equal(2, (int)box["actual"]!["index"]!);
        Assert.Equal(20, (int)box["actual"]!["bounds"]!["height"]!);
        Assert.Equal(3, (int)Fail("""{"name":"score","inside":{"x":0,"y":0,"width":100,"height":100}}""")["actual"]!["index"]!);
        var top = Fail("""{"entity":"player","topAt":{"x":7,"y":2}}""");
        Assert.Equal("frame[1].topAt", (string?)top["path"]);
        Assert.Equal("overlay", (string?)top["actual"]!["name"]);
        Assert.Equal(7, (int)top["actual"]!["index"]!);
        Assert.Null(top["actual"]!["entity"]);
        var clipped = Fail("""{"name":"score","topAt":{"x":35,"y":43}}""");
        Assert.Equal(0, (int)clipped["actual"]!["index"]!);
        Assert.Null(Fail("""{"name":"off","topAt":{"x":-9,"y":1}}""")["actual"]);
        foreach (string condition in new[] {
            """{"name":"typo","text":"?"}""", """{"name":"typo","topAt":{"x":0,"y":1}}""",
            """{"name":"typo","inside":{"x":0,"y":0,"width":100,"height":100}}""",
            """{"entity":"player","name":"score","visible":true}""" })
            Assert.True((bool)Fail(condition)["missing"]!);
    }

    [Theory]
    // TRX truncates long arguments. Keep a unique case name before each JSON value.
    [InlineData("empty", """{}""")]
    [InlineData("no-target", """{"visible":true}""")]
    [InlineData("no-condition", """{"name":"score"}""")]
    [InlineData("blank-name", """{"name":" ","text":"a"}""")]
    [InlineData("blank-entity", """{"entity":"","visible":false}""")]
    [InlineData("unknown-condition", """{"name":"score","visible":true,"colour":"red"}""")]
    [InlineData("null-text", """{"name":"score","text":null,"visible":true}""")]
    [InlineData("null-visible", """{"name":"score","visible":null,"text":"a"}""")]
    [InlineData("duplicate-key", """{"name":"score","text":"a","text":"b"}""")]
    [InlineData("missing-y", """{"name":"score","topAt":{"x":1}}""")]
    [InlineData("quoted-nan", """{"name":"score","topAt":{"x":"NaN","y":0}}""")]
    [InlineData("nan", """{"name":"score","topAt":{"x":NaN,"y":0}}""")]
    [InlineData("infinity", """{"name":"score","topAt":{"x":1e100,"y":0}}""")]
    [InlineData("negative-width", """{"name":"score","inside":{"x":0,"y":0,"width":-1,"height":2}}""")]
    [InlineData("negative-height", """{"name":"score","inside":{"x":0,"y":0,"width":1,"height":-2}}""")]
    [InlineData("unknown-coordinate", """{"name":"score","inside":{"x":0,"y":0,"width":1,"height":2,"z":3}}""")]
    [InlineData("null-condition", "null")]
    public void BadFrameConditionsAreInputErrors(string scenario, string invalid)
    {
        Run(Game(Draw), 2, "verify", "--checks", Write("""[{"tick":0,"frame":[""" + invalid + "]}]", scenario + ".json"));
    }

    [Theory]
    [InlineData("$", "[]")]
    [InlineData("$[0]", "[null]")]
    [InlineData("$[0].expect", """[{"tick":0,"expect":{}}]""")]
    [InlineData("$[1].tick", """[{"tick":0,"expect":{"x":0}},{"tick":0,"expect":{"x":0}}]""")]
    [InlineData("$[0].tick", """[{"tick":"oops","expect":{"x":0}}]""")]
    [InlineData("$[0].frame", """[{"tick":0,"frame":[]}]""")]
    [InlineData("$[0].frame[0].text", """[{"tick":0,"frame":[{"name":"score","text":null}]}]""")]
    [InlineData("$[0].frame[1]", """[{"tick":0,"frame":[{"name":"a","visible":true},{"name":"b"}]}]""")]
    public void CheckErrorsLocateTheSameFieldInFilesAndInlineCases(string path, string checks)
    {
        var cli = Game(Draw);
        var file = Run(cli, 2, "verify", "--checks", Write(checks));
        var suite = """[{"name":"bad","inputs":[{"ticks":1,"input":{"right":true}}],"checks":CHECKS}]""";
        var inline = Run(cli, 2, "verify", "--cases", Write(suite.Replace("CHECKS", checks), "cases.json"));
        string message = file["error"]!.ToString();
        Assert.StartsWith(path + ": ", message);
        Assert.Equal("$[0].checks" + message[1..], inline["error"]!.ToString());
    }

    [Fact]
    public void InlineAndFileChecksIsolateMissingDrawAndGameFailures()
    {
        const string checks = """[{"tick":0,"frame":[{"name":"score","text":"1 / 3"}]}]""";
        string file = Write(checks);
        string suite = Write("""
            [{"name":"external","inputs":[{"ticks":1,"input":{"right":true}}],"checks":FILE},
             {"name":"inline","inputs":[{"ticks":1,"input":{"right":true}}],"checks":CHECKS,"observe":[0]},
             {"name":"state","inputs":[{"ticks":1,"input":{"right":true}}],"checks":[{"tick":0,"expect":{"x":0}}]}]
            """.Replace("FILE", JsonValue.Create(file)!.ToJsonString()).Replace("CHECKS", checks), "cases.json");
        int calls = 0;
        var ok = Run(Game((game, f) => { calls++; Draw(game, f); }), 0, "verify", "--cases", suite);
        Assert.Equal(2, calls);
        Assert.Single(ok["results"]![1]!["observations"]!.AsArray());
        Run(Game(null), 2, "verify", "--checks", file);
        var failures = Run(Game(null), 2, "verify", "--cases", suite);
        Assert.Equal(2, (int)failures["failed"]!);
        Assert.True((bool)failures["results"]![2]!["ok"]!);
        var mutating = Game((game, f) => { Draw(game, f); game.World.Read<Position>()[0].X++; });
        Assert.Equal("frame", (string?)Run(mutating, 3, "verify", "--checks", file)["phase"]);
        var broken = Run(mutating, 3, "verify", "--cases", suite);
        Assert.Equal(2, (int)broken["failed"]!);
        Assert.True((bool)broken["results"]![2]!["ok"]!);
        foreach (string input in new[] { """{"tick":0}""", """{"tick":0,"frame":[]}""",
                     """{"tick":0,"frame":null,"expect":{"x":0}}""", """{"tick":0,"expect":{},"frame":[]}""" })
            Run(Game(Draw), 2, "verify", "--checks", Write("[" + input + "]"));
    }

    [Fact]
    public void ViewportTangencyAndRotatedClipCornersHaveNoVisibleArea()
    {
        var f = new Frame2D();
        f.Begin(100, 100);
        f.Ellipse(new(-10, 10, 10, 10), Color.Red);
        using (f.Translate(50, 10))
        using (f.Rotate(37))
        using (f.Clip(new(20, 15, 10, 5)))
        {
            Tile(f, 10, true);
            f.Ellipse(new(10, 10, 10, 10), Color.Red);
        }
        f.End();
        var p = Vector2.Transform(new(20, 15), f[1].World);
        Assert.False(f[0].Covers(new(0, 15)));
        for (int i = 0; i < f.Count; i++)
        {
            Assert.False(f[i].Visible(100, 100));
            Assert.False(f[i].Covers(p));
        }
    }

    [Fact]
    public void StackedTilesUseLocalEdgesAfterMirroring()
    {
        foreach (bool upper in new[] { false, true })
        foreach (bool lower in new[] { false, true })
        {
            var f = new Frame2D();
            f.Begin(100, 100);
            using (f.Translate(50, 50))
            using (f.Transform(Matrix3x2.CreateScale(-1, -1)))
            {
                Tile(f, 10, upper);
                using (f.Translate(0, 10)) Tile(f, 10, lower);
            }
            f.End();
            Assert.False(f[0].Covers(new(35, 30)));
            Assert.True(f[1].Covers(new(35, 30)));
        }
    }

    private static void Tile(Frame2D f, int x, bool polygon)
    {
        if (polygon) f.Polygon(Color.Red, new(x, 10), new(x + 10, 10), new(x + 10, 20), new(x, 20));
        else f.Rectangle(new(x, 10, 10, 10), Color.Red);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void AdjacentTilesShareOnlyTheirLeftAndTopEdges(bool left, bool right)
    {
        var f = new Frame2D();
        f.Begin(100, 100);
        Tile(f, 10, left);
        Tile(f, 20, right);
        f.End();
        Assert.False(f[0].Covers(new(20, 15)));
        Assert.True(f[1].Covers(new(20, 15)));
        Assert.True(f[0].Covers(new(10, 10)));
        Assert.False(f[0].Covers(new(14, 20)));
        Assert.False(f[1].Covers(new(30, 10)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MereContactHasNoAreaAndNeverHidesTheTopHit(bool transformed)
    {
        var matrix = transformed ? new Matrix3x2(0, 1, 1, 0, 24, 5) : Matrix3x2.Identity;
        var point = Vector2.Transform(new(20, 15), matrix);
        void Touching(Frame2D f)
        {
            using var transform = f.Transform(matrix);
            using var clip = f.Clip(new(20, 10, 10, 10));
            Tile(f, 10, true);
            f.Ellipse(new(10, 10, 10, 10), Color.Red);
        }
        var frame = new Frame2D();
        frame.Begin(100, 100);
        Touching(frame);
        frame.End();
        for (int i = 0; i < 2; i++)
        {
            Assert.False(frame[i].Visible(100, 100));
            Assert.False(frame[i].Covers(point));
        }
        var game = Game((_, f) =>
        {
            f.Begin(100, 100);
            using (f.Group(name: "back")) f.Rectangle(new(0, 0, 100, 100), Color.White);
            Touching(f);
        });
        string xy = FormattableString.Invariant($"{point.X},{point.Y}");
        Assert.Single(Run(game, 0, "frame", "--at", xy)["commands"]!.AsArray());
        string json = """[{"tick":0,"frame":[{"name":"back","topAt":{"x":X,"y":Y}}]}]""";
        Run(game, 0, "verify", "--checks", Write(json.Replace("X", xy.Split(',')[0]).Replace("Y", xy.Split(',')[1])));
    }
}
