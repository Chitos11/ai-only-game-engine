using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tests;

public sealed class RegisteredSceneTests
{
    private sealed record Meter([property: ComponentRange(0, 10)] float Amount, int Lives = 3);
    private sealed record Inventory(Meter[] Items, Dictionary<string, Meter> Bonuses);
    private sealed record Tree(int Value, Tree[] Children);
    private sealed record Mode(int Count);
    private sealed class ReadOnly { public int Value { get; } = 7; }
    private sealed class Ignored
    {
        [JsonIgnore] public int Secret { get; set; }
        public int Value { get; set; }
    }
    private sealed class Discarded
    {
        public int Value { get; }
        public Discarded(int value) => Value = 0;
    }
    private sealed class Unstable
    {
        public int Count { get; }
        public Unstable(int count = 0) => Count = count + 1;
    }

    private sealed class TestGame : Simulation<int>
    {
        public static void Register(ComponentRegistry registry)
        {
            registry.Register<Meter>("game.meter", 2);
            registry.Register<Inventory>("game.inventory");
            registry.Register<Tree>("game.tree");
            registry.RegisterResource<Mode>("game.mode");
            registry.Register<Mode>("game.runtime", runtimeOnly: true);
            RandomStreams.Register(registry);
        }

        public TestGame() : base(60) => Register(Components);
        public void Read(string json, Action<World, SceneValidation>? validate = null) => LoadScene(json, validate);
        protected override void Update(int input) { }
    }

    private static string Scene(string components, string types = "{}") => $$$"""
        {"format":1,"resources":{"game.mode":{"count":2}},
         "entities":[{"id":"p","components":{{{components}}}}],"types":{{{types}}}}
        """;

    private static SceneLoadException Reject(string json)
    {
        var game = new TestGame();
        var before = game.World;
        var hash = game.StateHash();
        var ex = Assert.Throws<SceneLoadException>(() => game.Read(json));
        Assert.Same(before, game.World);
        Assert.Equal(hash, game.StateHash());
        return ex;
    }

    [Fact]
    public void NewRegistrationsSupplyDefaultsAndExactVersionsRegardlessOfFieldOrder()
    {
        var game = new TestGame();
        game.Read("""
            {"format":1,"entities":[{"components":{"game.meter":{"amount":1.23456789012345}},"id":"z"},
              {"id":"a","components":{"game.meter":{"amount":0,"lives":1}}}],
             "resources":{"game.mode":{"count":5}},"types":{"game.meter":2}}
            """);
        Assert.Equal(["z", "a"], game.World.Entities.Select(e => e.Id));
        Assert.Equal(new Meter(1.23456789012345f), game.World.Find("z").Get<Meter>());
        Assert.Equal(1, game.World.Find("a").Get<Meter>().Lives);
        Assert.Equal(5, game.World.GetResource<Mode>().Count);
        var snapshot = game.SaveSnapshot();
        game.RestoreSnapshot(snapshot);
        Assert.Equal(snapshot, game.SaveSnapshot());
        var json = JsonNode.Parse(snapshot)!;
        json["entities"]![0]!["components"]!["game.meter"]!.AsObject().Remove("lives");
        Assert.Throws<InvalidDataException>(() => game.RestoreSnapshot(JsonSerializer.SerializeToUtf8Bytes(json)));
    }

    [Fact]
    public void DescribeRebasesRecursiveReferencesAndKeepsLegacyScenes()
    {
        JsonElement Describe(Type? legacy)
        {
            var cli = new GameCli<TestGame, int>
            {
                DefaultScene = "unused", SceneType = legacy, RegisterComponents = TestGame.Register,
                Load = _ => throw new InvalidOperationException(), Inspect = (_, _) => new { }
            };
            using var output = new StringWriter();
            Assert.Equal(0, cli.Run(["describe"], output));
            return JsonSerializer.Deserialize<JsonElement>(output.ToString()).GetProperty("scene");
        }
        var scene = Describe(null);
        Assert.DoesNotContain("engine.random", scene.GetRawText());
        Assert.DoesNotContain("game.runtime", scene.GetRawText());
        var properties = scene.GetProperty("properties");
        var names = properties.GetProperty("entities").GetProperty("items").GetProperty("properties")
            .GetProperty("components").GetProperty("properties");
        var meter = names.GetProperty("game.meter").GetProperty("properties");
        Assert.Equal(10, meter.GetProperty("amount").GetProperty("maximum").GetDouble());
        Assert.Equal(2, properties.GetProperty("types").GetProperty("properties").GetProperty("game.meter")
            .GetProperty("const").GetInt32());
        Assert.Contains("\"$ref\"", names.GetProperty("game.tree").GetRawText());
        void CheckReferences(JsonElement node)
        {
            if (node.ValueKind == JsonValueKind.Array)
                foreach (var item in node.EnumerateArray()) CheckReferences(item);
            if (node.ValueKind != JsonValueKind.Object) return;
            foreach (var field in node.EnumerateObject())
            {
                if (field.Name != "$ref") { CheckReferences(field.Value); continue; }
                string pointer = field.Value.GetString()!;
                Assert.StartsWith("#/properties/", pointer);
                var target = scene;
                foreach (var key in pointer[2..].Split('/')) target = target.GetProperty(key);
                Assert.True(target.TryGetProperty("properties", out _) || target.TryGetProperty("items", out _));
            }
        }
        CheckReferences(scene);
        new TestGame().Read(Scene("""{"game.tree":{"value":1,"children":[{"value":2,"children":[]}]}}"""));
        Assert.True(Describe(typeof(Mode)).GetProperty("properties").TryGetProperty("count", out _));
    }

    [Fact]
    public void NestedArrayAndDictionaryRangesAndRequiredFieldsAccumulate()
    {
        var ex = Reject(Scene("""
            {"game.inventory":{"items":[{"amount":-1},{"amount":11},{"lives":4}],
                               "bonuses":{"big":{"amount":12}}}}
            """));
        Assert.Equal(4, ex.ErrorCount);
        var prefix = "$.entities[0].components['game.inventory'].";
        Assert.Equal(["items[0].amount", "items[1].amount", "items[2].amount", "bonuses.big.amount"],
            ex.Errors.Select(e => e.Path[prefix.Length..]));
        Assert.All(ex.Errors, e =>
        {
            Assert.StartsWith(prefix, e.Path);
            Assert.Equal("game.inventory", e.Component);
            Assert.Equal("p", e.Entity);
        });
    }

    [Theory]
    [InlineData("""{"game.meter":{"amount":2}}""", "{}", "game.meter")]
    [InlineData("""{"game.meter":{"amount":2}}""", """{"game.meter":1}""", "types['game.meter']")]
    [InlineData("{}", """{"game.mode":3}""", "types['game.mode']")]
    [InlineData("{}", """{"game.unknown":1}""", "types['game.unknown']")]
    [InlineData("{}", """{"engine.random":1}""", "types['engine.random']")]
    [InlineData("""{"game.mode":{}}""", "{}", "components['game.mode']")]
    [InlineData("""{"game.runtime":{}}""", "{}", "components['game.runtime']")]
    [InlineData("""{"game.tree":null}""", "{}", "game.tree")]
    [InlineData("""{"game.tree":{"value":1,"children":{} }}""", "{}", ".children")]
    [InlineData("""{"game.tree":{"value":1,"value":2,"children":[]}}""", "{}", ".value")]
    [InlineData("""{"game.tree":{"value":1,"children":[{"children":[]}]}}""", "{}", ".children[0].value")]
    public void RejectsWrongVersionsNamesShapesAndDuplicates(string components, string types, string location)
    {
        var problem = Assert.Single(Reject(Scene(components, types)).Errors);
        Assert.Contains(location, problem.Path);
    }

    [Theory]
    [InlineData("""{"format":1,"resources":{},"entities":[{"id":" ","components":{}}]}""", ".id")]
    [InlineData("""{"format":1,"resources":{},"entities":[{"components":{}}]}""", ".id")]
    [InlineData("""{"format":1,"resources":{},"entities":[{"id":"item"}]}""", ".components")]
    [InlineData("""{"format":1,"resources":{},"entities":[{"id":"item","components":{},"override":{}}]}""", ".override")]
    [InlineData("""{"format":1,"resources":{},"entities":[],"tick":0}""", ".tick")]
    [InlineData("""{"format":1,"resources":{},"entities":[],"format":1}""", ".format")]
    [InlineData("""{"format":2,"resources":{},"entities":[]}""", ".format")]
    [InlineData("""{"format":1,"resources":{"game.inventory":{}},"entities":[]}""", "['game.inventory']")]
    [InlineData("""{"format":1,"resources":{"engine.random":{}},"entities":[]}""", "['engine.random']")]
    [InlineData("""{"format":1,"resources":{},"entities":[],"types":[]}""", ".types")]
    public void InvalidDocumentsAreAtomic(string json, string suffix)
    {
        var error = Assert.Single(Reject(json).Errors);
        Assert.EndsWith(suffix, error.Path);
        if (suffix.Contains("random")) Assert.Contains("runtime", error.Message);
    }

    [Fact]
    public void RangeChecksApplyBeforeRoundingToFloat()
    {
        var ex = Reject(Scene("""{"game.meter":{"amount":10.00000000000000001}}""", """{"game.meter":2}"""));
        Assert.EndsWith(".amount", Assert.Single(ex.Errors).Path);
    }

    [Fact]
    public void AReadOnlyMemberIsReportedAtItsSuppliedLocation()
    {
        var game = new TestGame();
        game.Components.Register<ReadOnly>("test.value");
        var ex = Assert.Throws<SceneLoadException>(() => game.Read(Scene("""{"test.value":{"value":7}}""")));
        Assert.Equal("$.entities[0].components['test.value'].value", Assert.Single(ex.Errors).Path);
    }

    [Fact]
    public void EvenWhenTheListIsFullTheEntireFileIsCounted()
    {
        var members = Enumerable.Range(0, 45).Select(i => $"\"bad.name{i}\":{{}}");
        var ex = Reject(Scene("{" + string.Join(',', members) + "}"));
        Assert.Equal(45, ex.ErrorCount);
        Assert.Equal(20, ex.Errors.Count);
        Assert.Equal(Enumerable.Range(0, 20).Select(i => $"bad.name{i}"), ex.Errors.Select(e => e.Component));
    }

    [Fact]
    public void UnsavableIgnoredOrSilentlyChangedValuesAreRejected()
    {
        void Invalid<T>(string data) where T : notnull
        {
            var game = new TestGame();
            game.Components.Register<T>("test.value");
            string json = Scene("{\"test.value\":" + data + "}");
            var ex = Assert.Throws<SceneLoadException>(() => game.Read(json));
            Assert.Equal("test.value", Assert.Single(ex.Errors).Component);
            Assert.Empty(game.World.Entities);
        }
        Invalid<ReadOnly>("""{"value":7}""");
        Invalid<Discarded>("""{"value":2}""");
        Invalid<Ignored>("""{"secret":5}""");
        Invalid<Unstable>("{}");
        Invalid<Stack<int>>("[1,2]");
        Invalid<object>("{}");
    }

    [Fact]
    public void RulesCanPointToAnEntityBeforeCommitAndPopulatedWorldsAreProtected()
    {
        var game = new TestGame();
        var empty = game.World;
        var json = Scene("""{"game.meter":{"amount":1}}""", """{"game.meter":2}""");
        var ex = Assert.Throws<SceneLoadException>(() => game.Read(json, (candidate, errors) =>
        {
            Assert.NotSame(empty, candidate);
            errors.EntityError(candidate.Entities[0].Id, "game.meter", "Low meter.", "amount");
        }));
        Assert.Equal("$.entities[0].components['game.meter'].amount", Assert.Single(ex.Errors).Path);
        Assert.Same(empty, game.World);
        Assert.Empty(game.World.Entities);
        game.World.AddResource(new Mode(123));
        Assert.Throws<InvalidOperationException>(() => game.Read(json));
        Assert.Equal(123, game.World.GetResource<Mode>().Count);
        var other = new TestGame();
        other.World.Spawn("existing");
        Assert.Throws<InvalidOperationException>(() => other.Read(json));
        Assert.Equal("existing", Assert.Single(other.World.Entities).Id);
    }
}
