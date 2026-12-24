using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.Core;
using Engine.ThreeD;

namespace Engine.Tests;

public class ComponentTests
{
    private readonly record struct Health([property: ComponentRange(0, 100)] int Points);
    private sealed record Marker(string Label);

    private sealed class Demo : Simulation<int>
    {
        public static void RegisterComponents(ComponentRegistry registry)
        {
            registry.Register<Health>("test.health", 2);
            registry.Register<BoxBody3D>("engine.box3d");
        }

        public Demo() : base(60)
        {
            RegisterComponents(Components);
            var first = World.Spawn("z").Add(new Health(12));
            World.Spawn("removed").Add(new Health(10)).Add(new Marker("old"));
            World.Spawn("a").Add(new BoxBody3D(Vector3.Zero, Vector3.One)).Add(new Marker("new"));
            first.Add(new BoxBody3D(new(2, 3, 4), Vector3.One));
            World.Remove("removed");
        }

        protected override void Update(int input) =>
            World.ForEach<Health>((Entity _, ref Health health) => health = new(health.Points + 1));
    }

    private static JsonElement Invoke(int expected, params string[] args)
    {
        var cli = new GameCli<Demo, int>
        {
            DefaultScene = "demo",
            Load = _ => new Demo(),
            RegisterComponents = Demo.RegisterComponents,
            Inspect = (_, _) => throw new InvalidOperationException("Snapshot must not run.")
        };
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(expected, cli.Run(args, output, error));
        Assert.Empty((expected == 0 ? error : output).ToString());
        using var doc = JsonDocument.Parse((expected == 0 ? output : error).ToString());
        return doc.RootElement.Clone();
    }

    [Fact]
    public void RegistrationDrivesSchemaAndInspectionWithoutSnapshot()
    {
        Assert.True(Invoke(0, "--help").GetProperty("commands").TryGetProperty("inspect", out _));
        var schemas = Invoke(0, "describe").GetProperty("components");
        var health = schemas[1];
        Assert.Equal("test.health", health.GetProperty("name").GetString());
        Assert.Equal(2, health.GetProperty("version").GetInt32());
        var points = health.GetProperty("schema").GetProperty("properties").GetProperty("points");
        Assert.Equal(0, points.GetProperty("minimum").GetDouble());
        Assert.Equal(100, points.GetProperty("maximum").GetDouble());
        var box = schemas[0].GetProperty("schema").GetProperty("properties");
        Assert.False(box.TryGetProperty("bounds", out _));
        Assert.True(box.GetProperty("center").GetProperty("properties").TryGetProperty("z", out _));
        var match = Invoke(0, "inspect", "--ticks", "1", "--component", "test.health");
        var entity = Assert.Single(match.GetProperty("entities").EnumerateArray());
        var value = Assert.Single(entity.GetProperty("components").EnumerateObject());
        Assert.Equal("test.health", value.Name);
        Assert.Equal(13, value.Value.GetProperty("points").GetInt32());
    }

    [Fact]
    public void LateAttachmentsAndRemovalPreserveOrderAndExposeUnregisteredTypes()
    {
        var result = Invoke(0, "inspect");
        var entities = result.GetProperty("entities");
        Assert.Equal(["z", "a"], entities.EnumerateArray().Select(e => e.GetProperty("id").GetString()));
        var components = entities[0].GetProperty("components");
        Assert.Equal(["engine.box3d", "test.health"], components.EnumerateObject().Select(p => p.Name));
        var box = components.GetProperty("engine.box3d");
        Assert.False(box.TryGetProperty("bounds", out _));
        var center = box.GetProperty("center");
        Assert.Equal(2, center.GetProperty("x").GetSingle());
        Assert.Equal(3, center.GetProperty("y").GetSingle());
        Assert.Equal(4, center.GetProperty("z").GetSingle());
        var unknown = Assert.Single(result.GetProperty("unregistered").EnumerateArray());
        Assert.Equal("a", unknown.GetProperty("entity").GetString());
        Assert.Equal(nameof(Marker), unknown.GetProperty("type").GetString());
        Assert.Empty(Invoke(0, "inspect", "--entity", "z").GetProperty("unregistered").EnumerateArray());
    }

    [Theory]
    [InlineData("--entity", "missing")]
    [InlineData("--component", "test.missing")]
    [InlineData("--entity", "a", "--component", "test.health")]
    public void MissingSelectionsReturnJsonErrors(params string[] args)
    {
        var error = Invoke(2, ["inspect", .. args]);
        Assert.False(error.GetProperty("ok").GetBoolean());
        Assert.NotEmpty(error.GetProperty("error").GetString()!);
    }

    [Fact]
    public void RegistrationsAreLocalAndRejectInvalidOrDuplicateEntries()
    {
        var registry = new Demo().Components;
        foreach (var name in new[] { "", "demo", ".name", "a.", "a.b.c", "A.b", "a.b\n", "a. b", "1.a" })
            Assert.ThrowsAny<ArgumentException>(() => registry.Register<Marker>(name));
        Assert.Throws<ArgumentOutOfRangeException>(() => registry.Register<Marker>("test.marker", 0));
        Assert.Throws<ArgumentException>(() => registry.Register<Marker>("test.health"));
        Assert.Throws<ArgumentException>(() => registry.Register<Health>("test.marker"));
        registry.Register<Marker>("test.marker");
        new Demo().Components.Register<Marker>("test.marker");
    }

    [Fact]
    public void EmptyRegistryHidesInspectAndDiscoveryDoesNotLoadScenes()
    {
        var cli = new GameCli<Demo, int>
        {
            DefaultScene = "unused",
            Load = _ => throw new InvalidOperationException(),
            Inspect = (_, _) => new { },
            RegisterComponents = _ => { }
        };
        foreach (string command in new[] { "--help", "describe" })
        {
            using var output = new StringWriter();
            Assert.Equal(0, cli.Run([command], output));
            using var doc = JsonDocument.Parse(output.ToString());
            Assert.False(doc.RootElement.GetProperty("commands").TryGetProperty("inspect", out _));
            Assert.False(doc.RootElement.GetProperty("commands").TryGetProperty("snapshot", out _));
        }
        Assert.Equal(2, cli.Run(["inspect"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, cli.Run(["snapshot"], TextWriter.Null, TextWriter.Null));
    }
}
