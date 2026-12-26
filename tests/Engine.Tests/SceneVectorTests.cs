using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.ThreeD;
using Engine.TwoD;
using Relay;

namespace Engine.Tests;

public class SceneVectorTests
{
    private sealed record Point(Vector2 Offset);
    private sealed record PathData(Point Start, List<Vector3> Points)
    {
        public Vector4 Tint { get; init; }
    }

    private static string Scene(string data) =>
        $$$"""{"format":1,"resources":{},"entities":[{"id":"a","components":{{{data}}}}]}""";

    [Fact]
    public void PartialVectorsReportEachMissingCoordinateEvenInsideObjectsAndLists()
    {
        var registry = new ComponentRegistry();
        registry.Register<PathData>("demo.path");
        registry.Register<Vector3>("demo.origin");
        var ex = Assert.Throws<SceneLoadException>(() => registry.CreateWorldFromScene(Scene("""
            {"demo.path":{"start":{"offset":{"x":1}},"points":[{"x":1,"y":2,"z":3},{"y":4}],
              "tint":{"x":0,"y":1,"z":2}},"demo.origin":{"x":0,"z":1}}
            """)));
        Assert.Equal(["['demo.path'].start.offset.y", "['demo.path'].points[1].x",
            "['demo.path'].points[1].z", "['demo.path'].tint.w", "['demo.origin'].y"],
            ex.Errors.Select(e => e.Path["$.entities[0].components".Length..]));
        Assert.All(ex.Errors, e => Assert.Equal("a", e.Entity));
    }

    [Fact]
    public void SceneSchemaRequiresVectorFieldsWithoutChangingOmissionOrComponentSchemas()
    {
        var registry = new ComponentRegistry();
        registry.Register<PathData>("demo.path");
        var world = registry.CreateWorldFromScene(Scene("""
            {"demo.path":{"start":{"offset":{"x":0,"y":0}},"points":[]}}
            """));
        Assert.Equal(Vector4.Zero, world.Find("a").Get<PathData>().Tint);
        var path = registry.DescribeScene()["properties"]!["entities"]!["items"]!["else"]!["properties"]!
            ["components"]!["properties"]!["demo.path"]!;
        static string[] Required(JsonNode node) =>
            node["required"]!.AsArray().Select(x => x!.GetValue<string>()).ToArray();
        Assert.DoesNotContain("tint", Required(path));
        var props = path["properties"]!;
        Assert.Equal(["x", "y"], Required(props["start"]!["properties"]!["offset"]!));
        Assert.Equal(["x", "y", "z"], Required(props["points"]!["items"]!));
        Assert.Equal(["x", "y", "z", "w"], Required(props["tint"]!));
        Assert.Null(registry.Describe().Single().Schema["properties"]!["tint"]!["required"]);
    }

    [Fact]
    public void EngineConstructorsExplainWhatIsAllowedAtTheRelevantPath()
    {
        var registry = new ComponentRegistry();
        registry.Register<CircleBody2D>("demo.circle");
        registry.Register<BoxBody2D>("demo.body");
        registry.Register<BoxBody3D>("demo.pilot");
        registry.Register<Box3D>("demo.wall");
        registry.Register<Camera2D>("demo.camera");
        var ex = Assert.Throws<SceneLoadException>(() => registry.CreateWorldFromScene(Scene("""
            {
              "demo.circle":{"position":{"x":0,"y":0},"radius":-1},
              "demo.body":{"center":{"x":0,"y":0},"size":{"x":1,"y":0}},
              "demo.pilot":{"center":{"x":0,"y":0,"z":0},"size":{"x":1,"y":1,"z":-1}},
              "demo.wall":{"center":{"x":0,"y":0,"z":0},"size":{"x":-1,"y":1,"z":1}},
              "demo.camera":{"viewport":{"x":0,"y":1}}
            }
            """)));
        Assert.Equal(["radius", "size", "size", "size", "viewport"], ex.Errors.Select(e => e.Path.Split('.').Last()));
        Assert.All(ex.Errors, error =>
        {
            Assert.Equal("a", error.Entity);
            Assert.Contains("finite", error.Message);
            Assert.Contains("greater than zero", error.Message);
        });
        var center = Assert.Throws<ArgumentOutOfRangeException>(() =>
            new BoxBody3D(new(float.MaxValue, 0, 0), Vector3.One));
        Assert.Contains("finite", center.Message);
    }

    [Fact]
    public void RelayRegistersOnlyResourcesItUses()
    {
        var registry = new ComponentRegistry();
        RelayGame.RegisterComponents(registry);
        Assert.Equal(["relay.progress", "relay.rules"], registry.DescribeResources().Select(r => r.Name));
    }
}
