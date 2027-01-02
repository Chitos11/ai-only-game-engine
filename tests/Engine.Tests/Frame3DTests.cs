using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Models;
using Engine.ThreeD;
using Starter;

namespace Engine.Tests;

public sealed class Frame3DTests
{
    // At z = -2 the plane covers the middle 32 x 32 pixels of a 64 x 64 scene.
    private static readonly Mesh3D Plane = new(
        [new(-1,-1,0), new(1,-1,0), new(1,1,0), new(-1,1,0), new(99,99,99)], [0,1,2, 0,2,3]);
    private static readonly Camera3D Camera = new(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, MathF.PI/2, .1f, 10);
    private static readonly Matrix4x4 Back = Matrix4x4.CreateTranslation(0, 0, -2);

    private static GameCli<Demo, Input> Game(Action<Demo, IRenderer3D> draw) => new()
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter", "level.json"),
        Load = path => new Demo(File.ReadAllText(path)),
        Inspect = (game, id) => game.Snapshot(id),
        Scene3D = SceneProfile.Create<Demo>(64, 64, draw)
    };

    private static JsonNode Query(GameCli<Demo, Input> game, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var errors = new StringWriter();
        int code = game.Run(["frame3d", .. args], output, errors);
        Assert.True(code == expected, $"Expected {expected}, got {code}. {output}{errors}");
        return JsonNode.Parse(output.ToString().Length > 0 ? output.ToString() : errors.ToString())!;
    }

    private static void Overlap(Demo game, IRenderer3D r)
    {
        r.Begin(Camera, 0xffffff, 0xffffff);
        using (r.Group(name: "tile"))
        using (r.Group(entity: "player"))
        {
            r.Draw(Plane, Back, 0x336699);
            using (r.Group(name: "front"))
                r.Draw(Plane, Matrix4x4.CreateScale(.5f) * Matrix4x4.CreateTranslation(.5f, 0, -1), 0, false);
            r.Draw(Plane, Back, 0xffffff);
        }
        r.Draw(Plane, Matrix4x4.CreateTranslation(0, 0, 1), 0);
    }

    [Fact]
    public void CountsOnlyTheFrontmostPixelsAndPreservesTheClippedBounds()
    {
        var result = Query(Game(Overlap), 0, "--ticks", "2");
        Assert.Equal(2, (int)result["tick"]!);
        Assert.True((bool)result["hashChecked"]!);
        Assert.Equal(4, (int)result["total"]!);
        Assert.Equal(2, (int)result["visible"]!);
        Assert.Equal(1, (int)result["hidden"]!);
        Assert.Equal(1, (int)result["outside"]!);
        Assert.Equal(-1, (double)result["camera"]!["direction"]![2]!);
        var rows = result["objects"]!.AsArray();
        Assert.Equal([512, 1024, 0, 0], rows.Select(row => (int)row!["pixels"]!).ToArray());
        var first = rows[0]!;
        Assert.Equal(2, (int)first["triangles"]!);
        Assert.Equal(2, (double)first["distance"]!);
        Assert.Equal(1, (double)first["world"]!["max"]![0]!);
        Assert.Equal(32, (double)first["screen"]!["width"]!);
        Assert.Equal("tile", (string?)rows[2]!["name"]);
        Assert.Equal("player", (string?)rows[1]!["entity"]);
        Assert.False(rows[3]!.AsObject().ContainsKey("name"));
        Assert.Null(rows[3]!["screen"]);
        Assert.False(first.AsObject().ContainsKey("color"));
        Assert.False(first.AsObject().ContainsKey("transform"));
    }

    [Theory]
    [InlineData(0, -2, false, false, 1024, "visible")]
    [InlineData(2, -2, false, false, 512, "visible")]
    [InlineData(4, -2, false, false, 0, "outside")]
    [InlineData(0, 2, false, false, 0, "outside")]
    [InlineData(0, -11, false, false, 0, "outside")]
    [InlineData(0, -2, true, true, 0, "hidden")]
    [InlineData(0, -2, false, true, 1024, "visible")]
    public void ClippingAndCulling(int x, int z, bool cull, bool flip, int pixels, string state)
    {
        var row = Query(Game((_, r) =>
        {
            r.Begin(Camera, 0, 0);
            r.CullBackFaces = cull;
            r.Draw(Plane, Matrix4x4.CreateScale(flip ? -1 : 1, 1, 1) * Matrix4x4.CreateTranslation(x, 0, z), 0);
        }), 0)["objects"]![0]!;
        Assert.Equal(pixels, (int)row["pixels"]!);
        Assert.Equal(state, (string?)row["state"]);
        if (state != "outside") Assert.Equal(x == 2 ? 16 : 32, (double)row["screen"]!["width"]!);
    }

    [Fact]
    public void NearPlaneCutsEdgesEvenWhenEveryVertexIsOutside()
    {
        var result = Query(Game((_, r) =>
        {
            r.Begin(Camera, 0, 0);
            var mesh = new Mesh3D([new(-3,-1,-2), new(3,-1,-2), new(0,1,1)], [0,1,2]);
            r.Draw(mesh, Matrix4x4.Identity, 0);
        }), 0);
        var row = result["objects"]![0]!;
        Assert.True((int)row["pixels"]! > 0);
        Assert.Equal(64, (double)row["screen"]!["width"]!);
        Assert.Equal(0, (double)row["screen"]!["y"]!);
    }

    [Fact]
    public void PickAtScenePixelsReturnsOneObjectOrNull()
    {
        var game = Game(Overlap);
        var row = Query(game, 0, "--at", "33,30", "--detail", "true")["at"]!;
        Assert.Equal(1, (int)row["index"]!);
        Assert.Equal(16, row["transform"]!.AsArray().Count);
        Assert.False((bool)row["lit"]!);
        Assert.True((bool)row["doubleSided"]!);
        Assert.Equal("#000000", (string?)row["color"]);
        var sky = Query(game, 0, "--at", "0,0").AsObject();
        Assert.True(sky.ContainsKey("at"));
        Assert.Null(sky["at"]);
        Assert.Null(Query(game, 0, "--at", "33,30", "--name", "tile")["at"]);
    }

    [Fact]
    public void GroupsSumPixelsAndPageInFirstDrawOrderAfterFiltering()
    {
        var game = Game(Overlap);
        var page = Query(game, 0, "--groups", "true", "--entity", "player", "--limit", "1");
        Assert.Equal(3, (int)page["total"]!);
        Assert.Equal(2, (int)page["matched"]!);
        Assert.Equal("--from 1 --limit 1", (string?)page["next"]);
        var group = page["groups"]![0]!;
        Assert.Equal(2, (int)group["count"]!);
        Assert.Equal(512, (int)group["pixels"]!);
        Assert.Equal(16, (double)group["screen"]!["x"]!);
        var hidden = Query(game, 0, "--state", "hidden", "--name", "tile");
        Assert.Equal(2, (int)hidden["objects"]![0]!["index"]!);
        var next = Query(game, 0, "--from", "1", "--limit", "1", "--state", "visible");
        Assert.Equal(1, (int)next["objects"]![0]!["index"]!);
        Assert.Null(next["next"]);
        Assert.Equal(0, (int)Query(game, 0, "--model", "other")["matched"]!);
    }

    [Theory]
    [InlineData("--state", "missing")]
    [InlineData("--at", "-1,0")]
    [InlineData("--at", "0,64")]
    [InlineData("--at", "64,2")]
    [InlineData("--at", "1.5,10")]
    [InlineData("--limit", "0")]
    [InlineData("--from", "-1")]
    [InlineData("--entity", "nonexistent")]
    [InlineData("--groups", "bad")]
    [InlineData("--detail", "bad")]
    [InlineData("--unknown", "value")]
    public void BadOptions(string key, string value) => Query(Game(Overlap), 2, key, value);

    [Fact]
    public void RejectsInvalidGroupsAndMutationLikeFrame()
    {
        Query(Game(Overlap), 2, "--groups", "true", "--detail", "true");
        Query(Game((game, r) =>
        {
            r.Begin(Camera, 0, 0);
            using var scope = r.Group(entity: "missing");
            r.Draw(Plane, Back, 0);
        }), 3);
        Query(Game((_, r) => { r.Begin(Camera, 0, 0); r.Group(name: "open"); }), 3);
        var failed = Query(Game((game, r) => { Overlap(game, r); game.Step(default); }), 3);
        Assert.Equal("frame", (string?)failed["phase"]);
        Assert.Contains("Drawing changed the game state", failed.ToString());
    }
}
