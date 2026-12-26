using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public sealed class PrefabSceneTests
{
    private sealed record Point([property: ComponentRange(0, 20)] int X, int Y, int Z = 7);
    private sealed record Shape(Point Corner, int[] Sizes, Dictionary<string, Point> Points, Point? Target);
    private sealed record Tag;
    private sealed record Internal;
    private sealed record Loadout(List<int> Gear, Dictionary<string, List<int>> Slots);
    private sealed record Marker(Vector2 Position);
    private sealed record Route(Marker[] Stops, Marker Start);

    private static void Register(ComponentRegistry registry)
    {
        registry.Register<Shape>("test.shape");
        registry.Register<Point>("test.point");
        registry.Register<Tag>("test.tag");
        registry.Register<Loadout>("test.loadout");
        registry.Register<Vector2>("test.vector", 2);
        registry.Register<Internal>("test.hidden", runtimeOnly: true);
        registry.RegisterResource<Tag>("test.level");
        registry.Register<CircleBody2D>("test.circle");
    }

    private sealed class Game : Simulation<int>
    {
        public Game(string scene) : base(60)
        {
            Register(Components);
            LoadScene(scene);
        }

        protected override void Update(int input) { }
    }

    private const string Document = """
        {
          "format":1, "resources":{},
          "entities":[
            {"id":"z","prefab":"third","components":{"test.shape":{"corner":{"y":6},"target":null}}},
            {"id":"a","prefab":"second"},
            {"id":"b","prefab":"second"}
          ],
          "prefabs":{
            "third":{"prefab":"second","remove":["test.tag"],"components":{"test.shape":{"sizes":[9]}}},
            "second":{"prefab":"base","components":{"test.shape":{"corner":{"x":3},"points":{"new":{"x":9,"y":8}}}}},
            "base":{"components":{"test.tag":{},"test.shape":{"corner":{"x":1,"y":2},"sizes":[1,2],
              "points":{"old":{"x":1,"y":2}},"target":{"x":1,"y":2}}}}
          }
        }
        """;

    private static string Scene(string definitions, string entities = "") =>
        $$$"""{"format":1,"resources":{},"prefabs":{ {{{definitions}}} },"entities":[{{{entities}}}]}""";

    private static SceneLoadException Invalid(string definitions, string entities = "") =>
        Assert.Throws<SceneLoadException>(() => new Game(Scene(definitions, entities)));

    [Fact]
    public void InheritsForwardDeclarationsAndReplacesCollectionsAndNullWithoutSharingMutableState()
    {
        var world = new Game(Document).World;
        Assert.Equal(["z", "a", "b"], world.Entities.Select(e => e.Id));
        var z = world.Find("z");
        Assert.False(z.Has<Tag>());
        var s = z.Get<Shape>();
        Assert.Equal(new Point(3, 6), s.Corner);
        Assert.Null(s.Target);
        Assert.Equal([9], s.Sizes);
        Assert.Equal("new", Assert.Single(s.Points).Key);
        var a = world.Find("a");
        Assert.True(a.Has<Tag>());
        a.Get<Shape>().Sizes[0] = 55;
        Assert.Equal([1, 2], world.Find("b").Get<Shape>().Sizes);
        Assert.NotNull(a.Get<Shape>().Target);
    }

    [Fact]
    public void MutableMembersAreIndependentAcrossEntitiesAndLoadsAndMatchDirectEdits()
    {
        const string components = """
            {"test.loadout":{"gear":[1,2],"slots":{"bag":[3,4]}}}
            """;
        string json = Scene($$$""" "kit":{"components":{{{components}}}} """,
            """{"id":"A","prefab":"kit"},{"id":"B","prefab":"kit"}""");
        var inherited = new Game(json);
        var other = new Game(json);
        var direct = new Game($$$"""
            {"format":1,"resources":{},"entities":[{"id":"A","components":{{{components}}}},
              {"id":"B","components":{{{components}}}}]}
            """);
        var original = other.StateHash();
        Assert.Equal(original, direct.StateHash());
        Assert.Equal(original, inherited.StateHash());
        foreach (var game in new[] { inherited, direct })
        {
            var a = game.World.Find("A").Get<Loadout>();
            var b = game.World.Find("B").Get<Loadout>();
            Assert.NotSame(a, b);
            Assert.NotSame(a.Slots, b.Slots);
            a.Gear.Add(7);
            a.Slots["bag"][0] = 8;
            Assert.Equal([1, 2], b.Gear);
            Assert.Equal([3, 4], b.Slots["bag"]);
        }
        Assert.Equal(original, other.StateHash());
        Assert.NotEqual(original, inherited.StateHash());
        Assert.Equal(direct.StateHash(), inherited.StateHash());
    }

    [Fact]
    public void PartialDefinitionsNeedOnlyBeCompleteAtUseAndConstructorsRunOnTheResult()
    {
        const string prefabs = """
            "one":{"components":{"test.point":{"x":5}}},
            "two":{"components":{"test.circle":{"position":{"x":1,"y":3},"radius":-1}}}
            """;
        var game = new Game(Scene(prefabs, """{"id":"a","prefab":"one","components":{"test.point":{"y":4}}}"""));
        Assert.Equal(new Point(5, 4), game.World.Find("a").Get<Point>());
        var error = Invalid(prefabs, """{"id":"a","prefab":"one"},{"id":"b","prefab":"two"}""");
        Assert.Equal([("$.entities[0].components['test.point'].y", "a"),
                      ("$.entities[1].components['test.circle'].radius", "b")],
            error.Errors.Select(e => (e.Path, e.Entity)));
    }

    [Fact]
    public void IndependentErrorsKeepTheirOwnLocationEvenWhenSharedOrUnused()
    {
        var uses = Enumerable.Range(0, 100).Select(i => $$"""{"id":"e{{i}}","prefab":"bad"}""");
        var error = Invalid("""
            "bad":{"components":{"test.point":{"x":-1,"y":2}}},
            "unused":{"components":{"test.hidden":{},"test.level":{},"test.vector":{"x":3},
                "test.point":{"typo":4},"test.shape":{"points":{"name":{"x":5}}}}}
            """, string.Join(",", uses) + """,{"id":"last","prefab":"bad","components":{"test.point":{"y":"?"}}}""");
        Assert.Equal(7, error.ErrorCount);
        Assert.Equal([
            "$.prefabs['bad'].components['test.point'].x",
            "$.prefabs['unused'].components['test.hidden']",
            "$.prefabs['unused'].components['test.level']",
            "$.prefabs['unused'].components['test.vector']",
            "$.prefabs['unused'].components['test.point'].typo",
            "$.prefabs['unused'].components['test.shape'].points.name.y",
            "$.entities[100].components['test.point'].y"
        ], error.Errors.Select(e => e.Path));
        Assert.All(error.Errors.Take(6), e => Assert.Null(e.Entity));
        Assert.Equal("last", error.Errors.Last().Entity);
    }

    [Theory]
    [InlineData("""{"prefab":"missing"}""", ".prefab")]
    [InlineData("""{"prefab":"a"}""", "a -> a")]
    [InlineData("""{"remove":[]}""", ".remove")]
    [InlineData("""{"prefab":"b","remove":["test.unknown"]}""", ".remove[0]")]
    [InlineData("""{"prefab":"b","remove":["test.tag","test.tag"]}""", ".remove[1]")]
    [InlineData("""{"prefab":"b","remove":["test.tag"],"components":{"test.tag":{}}}""", ".remove[0]")]
    [InlineData("""{"resources":{}}""", ".resources")]
    public void RejectInvalidDefinitionsEvenWithoutUsers(string definition, string reason)
    {
        var error = Invalid("\"a\":" + definition + ""","b":{"components":{"test.tag":{}}}""");
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void UnknownBaseAndBadEntityRemovalAreLocal()
    {
        var ex = Invalid(""" "b":{"components":{"test.tag":{}}} """, """
            {"id":"a","prefab":"no"},{"id":"b","components":{},"remove":[]},
            {"id":"c","prefab":"b","remove":["test.point"]}
            """);
        Assert.Equal(["$.entities[0].prefab", "$.entities[1].remove", "$.entities[2].remove[0]"],
            ex.Errors.Select(e => e.Path));
        Assert.Equal(["a", "b", "c"], ex.Errors.Select(e => e.Entity));
    }

    [Fact]
    public void IterativeResolutionBoundsDepthAndListsCyclesInOrder()
    {
        static string Chain(int count, bool cycle = false) => string.Join(",", Enumerable.Range(0, count).Select(i =>
            i == count - 1 && !cycle ? $"\"p{i}\":{{\"components\":{{}}}}" :
            $"\"p{i}\":{{\"prefab\":\"p{(i + 1) % count}\"}}"));
        _ = new Game(Scene(Chain(16), """{"id":"p","prefab":"p0"}"""));
        Assert.Contains("16", Invalid(Chain(17)).Message);
        Assert.Contains("16", Invalid(Chain(10000)).Message);
        Assert.Contains("p0 -> p1 -> p2 -> p0", Invalid(Chain(3, true)).Message);
        Assert.Contains("p9999 -> p0", Invalid(Chain(10000, true)).Message);
    }

    [Fact]
    public void SunpostWallErrorFollowsTheInheritedCenter()
    {
        var root = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "sunpost", "level.json")))!;
        var courier = root["entities"]![0]!.AsObject();
        var components = courier["components"]!;
        components["engine.boxbody2d"]!["center"] = new JsonObject { ["x"] = 40, ["y"] = 152 };
        courier.Remove("components");
        courier["prefab"] = "courier";
        root["prefabs"] = new JsonObject { ["courier"] = new JsonObject { ["components"] = components } };
        var error = Assert.Throws<SceneLoadException>(() => new Sunpost.CourierGame(root.ToJsonString()));
        var detail = Assert.Single(error.Errors);
        Assert.Equal("$.prefabs['courier'].components['engine.boxbody2d'].center", detail.Path);
        Assert.Null(detail.Entity);
    }

    [Fact]
    public void AllFourWinningReplaysMatchEveryTickDespiteDifferentSceneHashes()
    {
        Compare<Starter.Input>("starter", s => new Starter.Demo(s));
        Compare<Relay.Move>("data", s => new Relay.RelayGame(s));
        Compare<Sunpost.Control>("sunpost", s => new Sunpost.CourierGame(s));
        Compare<Skyway.Drive>("skyway", s => new Skyway.SkyGame(s));

        static void Compare<T>(string folder, Func<string, Simulation<T>> load) where T : struct
        {
            var dir = Path.Combine(AppContext.BaseDirectory, folder);
            var original = File.ReadAllText(Path.Combine(dir, "level.json"));
            var root = JsonNode.Parse(original)!;
            var prefabs = new JsonObject();
            root["prefabs"] = prefabs;
            foreach (var entity in root["entities"]!.AsArray())
            {
                var components = entity!["components"]!.AsObject();
                var key = string.Join("+", components.Select(p => p.Key));
                entity["prefab"] = key;
                if (prefabs.ContainsKey(key)) continue;
                entity.AsObject().Remove("components");
                prefabs[key] = new JsonObject { ["components"] = components };
            }
            string copy = root.ToJsonString();
            Assert.NotEqual(SceneHash.Compute(Encoding.UTF8.GetBytes(original)), SceneHash.Compute(Encoding.UTF8.GetBytes(copy)));
            var direct = load(original);
            var inherited = load(copy);
            Assert.Equal(direct.StateHash(), inherited.StateHash());
            foreach (var segment in Replay<T>.Read(Path.Combine(dir, "win.json")).Inputs)
                for (int i = 0; i < segment.Ticks; i++)
                {
                    direct.Step(segment.Input);
                    inherited.Step(segment.Input);
                    Assert.Equal(direct.StateHash(), inherited.StateHash());
                }
            Assert.True(direct.Finished);
        }
    }

    [Fact]
    public void SchemaSeparatesSharedTypesFirstSeenInsideReplacementArrays()
    {
        var registry = new ComponentRegistry();
        registry.Register<Route>("test.route");
        var part = registry.DescribeScene()["properties"]!["entities"]!["items"]!["properties"]!
            ["components"]!["properties"]!["test.route"]!["properties"]!;
        var stops = part["stops"]!["items"]!["properties"]!["position"]!;
        Assert.NotNull(stops["required"]);
        var start = part["start"]!["properties"]!["position"]!;
        Assert.NotNull(start["properties"]);
        Assert.Null(start["required"]);
        registry.CreateWorldFromScene(Scene("""
            "base":{"components":{"test.route":{"start":{"position":{"x":1}}}}}
            """));
    }

    [Fact]
    public void RulesFollowNestedFieldsAndCollapseOnlyIdenticalInheritedFailures()
    {
        var registry = new ComponentRegistry();
        Register(registry);
        var ex = Assert.Throws<SceneLoadException>(() => registry.CreateWorldFromScene(Document, (world, errors) =>
        {
            foreach (var entity in world.Entities)
            {
                errors.EntityError(entity.Id, "test.shape", "Bad X.", "corner.x");
                errors.EntityError(entity.Id, "test.shape", "Bad Y.", "corner.y");
            }
        }));
        Assert.Equal(3, ex.ErrorCount);
        Assert.Contains(ex.Errors, e => e.Path == "$.prefabs['second'].components['test.shape'].corner.x" && e.Entity == null);
        Assert.Contains(ex.Errors, e => e.Path == "$.prefabs['base'].components['test.shape'].corner.y" && e.Entity == null);
        Assert.Contains(ex.Errors, e => e.Path == "$.entities[0].components['test.shape'].corner.y" && e.Entity == "z");
    }

    [Fact]
    public void SchemaKeepsReplacementCollectionsStrictAndMakesOnlyMergeableObjectsPartial()
    {
        var registry = new ComponentRegistry();
        Register(registry);
        var scene = registry.DescribeScene();
        var fields = scene["properties"]!;
        Assert.NotNull(fields["prefabs"]);
        var item = fields["entities"]!["items"]!;
        var full = item["else"]!["properties"]!["components"]!["properties"]!["test.shape"]!;
        Assert.NotNull(full["required"]);
        Assert.NotNull(full["properties"]!["corner"]!["required"]);
        var part = item["properties"]!["components"]!["properties"]!["test.shape"]!;
        Assert.Null(part["required"]);
        Assert.Null(part["properties"]!["corner"]!["required"]);
        var replacement = part["properties"]!["points"]!["additionalProperties"]!;
        Assert.True(replacement["required"] != null || replacement["$ref"]!.ToString().Contains("/else/"));
        Assert.Contains("prefabs", scene["allOf"]!.ToJsonString());
    }

    [Fact]
    public void ConflictingRemovalDoesNotCascadeIntoMissingConstructorArguments()
    {
        var problem = Assert.Single(Invalid("""
            "base":{"components":{"test.point":{"x":2,"y":1}}}
            """, """
            {"id":"x","prefab":"base","remove":["test.point"],"components":{"test.point":{}}}
            """).Errors);
        Assert.Equal("$.entities[0].remove[0]", problem.Path);
    }

    [Fact]
    public void DirectSourcesShowDefaultsWithoutInspectingRuntimeResources()
    {
        var cli = new GameCli<Game, int>
        {
            DefaultScene = "test", RegisterComponents = Register, Inspect = (_, _) => new { },
            Load = _ =>
            {
                var game = new Game("""
                    {"format":1,"resources":{},"entities":[{"id":"a","components":{"test.point":{"x":1,"y":2}}}]}
                    """);
                game.Components.RegisterResource<double>("test.diagnostics", runtimeOnly: true);
                game.World.AddResource(double.NaN);
                return game;
            }
        };
        using var output = new StringWriter();
        using var errors = new StringWriter();
        Assert.True(cli.Run(["scene", "--entity", "a"], output, errors) == 0, errors.ToString());
        var source = Assert.Single(JsonNode.Parse(output.ToString())!["sources"]!.AsObject());
        Assert.Equal("components['test.point'].z", source.Key);
        Assert.Equal("default", source.Value!.ToString());
    }

    [Fact]
    public void InvalidQueriesAndCustomScenesReturnInputErrorsWithoutPresentation()
    {
        GameCli<Game, int> Cli(Type? legacy = null) => new()
        {
            DefaultScene = "test", SceneType = legacy, RegisterComponents = Register,
            Load = _ => legacy == null ? new Game(Document) : throw new InvalidOperationException(),
            Play = (_, _) => throw new InvalidOperationException(), Inspect = (_, _) => new { }
        };
        using var error = new StringWriter();
        foreach (string[] args in new string[][] {
            ["--prefab", "missing"], ["--entity", "no"], ["--entity", "a", "--prefab", "base"],
            ["--from", "1"], ["--prefab", "base", "--limit", "0"], ["--prefab", "base", "--from", "-1"]
        })
            Assert.Equal(2, Cli().RunApp(["scene", .. args], TextWriter.Null, error));
        Assert.Equal(2, Cli(typeof(Tag)).RunApp(["scene"], TextWriter.Null, error));
        Assert.Contains("common scene", error.ToString());
    }

    [Fact]
    public void QueriesListTransitiveUsersAndTraceEditableFieldsAndDefaults()
    {
        var data = JsonNode.Parse(Document)!;
        var cli = new GameCli<Game, int>
        {
            DefaultScene = "test", RegisterComponents = Register, Load = _ => new Game(data.ToJsonString()),
            Inspect = (_, _) => new { }
        };
        JsonNode Query(params string[] args)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            Assert.True(cli.Run(["scene", .. args], output, error) == 0, error.ToString());
            Assert.Single(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
            return JsonNode.Parse(output.ToString())!;
        }
        var summary = Query();
        Assert.Equal(3, (int)summary["entityCount"]!);
        Assert.Equal(3, (int)summary["prefabs"]!["base"]!["uses"]!);
        Assert.Equal("second", (string?)summary["prefabs"]!["third"]!["prefab"]);
        var page = Query("--prefab", "second", "--from", "1", "--limit", "1");
        Assert.Equal("a", (string?)page["entities"]![0]);
        Assert.Equal("--from 2 --limit 1", (string?)page["next"]);
        Assert.Equal(2, (int)page["components"]!["test.shape"]!["corner"]!["y"]!);
        var entity = Query("--entity", "z");
        var sources = entity["sources"]!.AsObject();
        const string path = "components['test.shape'].corner";
        Assert.Equal("$.prefabs['second']." + path + ".x", (string?)sources[path + ".x"]);
        Assert.Null(sources[path + ".y"]);
        Assert.Equal("default", (string?)sources[path + ".z"]);
        Assert.Equal("default", (string?)sources["components['test.shape'].points.new.z"]);
        data["prefabs"]!["second"]!["components"]!["test.shape"]!["corner"]!["x"] = 11;
        Assert.Equal(11, (int)Query("--entity", "z")["components"]!["test.shape"]!["corner"]!["x"]!);
    }
}
