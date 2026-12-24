using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

public class SnapshotTests
{
    private readonly record struct Points(int Value);
    private sealed record Flag(bool Active);
    private sealed class Lossy { public bool Collected { get; internal set; } }
    private sealed record Target(Entity Owner);
    private sealed record Context(World World);
    private sealed record Callback(Action Run);
    private sealed class Counter { public int Value { get; set; } }
    private sealed record Reading([property: JsonNumberHandling(JsonNumberHandling.AllowNamedFloatingPointLiterals)] double Value);
    private sealed class Demo : Simulation<int>
    {
        public Action? DuringUpdate;
        public Demo() : base(60)
        {
            Components.Register<Points>("test.points", 3);
            Components.RegisterResource<Flag>("test.flag");
            World.AddResource(new Flag(true));
            World.Spawn("z").Add(new Points(12));
            World.Spawn("gone");
            World.Spawn("a").Add(new Points(20));
            World.Remove("gone");
        }

        protected override void Update(int input) => DuringUpdate?.Invoke();
    }

    [Fact]
    public void ResourcesAreLocalToEachWorldAndNamesAreUniqueAcrossBothKinds()
    {
        var game = new Demo();
        Assert.Throws<ArgumentException>(() => game.Components.Register<int>("test.flag"));
        Assert.Throws<ArgumentException>(() => game.Components.RegisterResource<int>("test.points"));
        Assert.Throws<ArgumentException>(() => game.Components.RegisterResource<Flag>("test.second"));
        Assert.Throws<InvalidOperationException>(() => game.World.AddResource(new Flag(false)));
        game.Components.RegisterResource<int>("test.counter", 2);
        game.World.AddResource(1);
        game.World.SetResource(42);
        Assert.Equal(42, game.World.GetResource<int>());
        Assert.Throws<KeyNotFoundException>(() => new World().GetResource<int>());
        var saved = game.SaveSnapshot();
        game.World.SetResource(5);
        game.RestoreSnapshot(saved);
        Assert.Equal(42, game.World.GetResource<int>());
    }

    [Fact]
    public void SnapshotUsesOnlyRegisteredNamesAndPreservesDeletedOrderGapsAndNextSpawn()
    {
        var game = new Demo();
        game.Components.Register<string>("test.unused");
        game.World.Spawn("last");
        game.World.Remove("last");
        game.Step(0);
        var bytes = game.SaveSnapshot();
        using var doc = JsonDocument.Parse(bytes);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("format").GetInt32());
        Assert.Equal(4, root.GetProperty("nextOrder").GetInt64());
        Assert.Equal(["test.flag", "test.points"], root.GetProperty("types").EnumerateObject().Select(p => p.Name));
        Assert.Equal(3, root.GetProperty("types").GetProperty("test.points").GetInt32());
        Assert.DoesNotContain(nameof(Points), root.GetRawText());
        var copy = new Demo();
        copy.RestoreSnapshot(bytes);
        game.World.Spawn("b").Add(new Points(30));
        copy.World.Spawn("b").Add(new Points(30));
        Assert.Equal(game.SaveSnapshot(), copy.SaveSnapshot());
        Assert.Equal(["z", "a", "b"], copy.World.Entities.Select(e => e.Id));
        using var result = JsonDocument.Parse(copy.SaveSnapshot());
        Assert.Equal([0L, 2L, 4L], result.RootElement.GetProperty("entities").EnumerateArray()
            .Select(e => e.GetProperty("order").GetInt64()));
    }

    [Fact]
    public void PayloadDictionaryInsertionOrderDoesNotAffectHash()
    {
        var game = new Demo();
        game.Components.RegisterResource<Dictionary<string, int>>("test.values");
        game.World.AddResource(new Dictionary<string, int> { ["z"] = 1, ["A"] = 2 });
        var hash = game.StateHash();
        game.World.SetResource(new Dictionary<string, int> { ["A"] = 2, ["z"] = 1 });
        Assert.Equal(hash, game.StateHash());
    }

    [Fact]
    public void SavingReportsAllUnregisteredStateButInspectionStillListsUnknownComponents()
    {
        var game = new Demo();
        game.World.Find("a").Add("hello");
        game.World.Find("z").Add(5);
        game.World.AddResource(1.0);
        var error = Assert.Throws<InvalidDataException>(() => game.SaveSnapshot());
        foreach (string name in new[] { "String", "Int32", "Double" }) Assert.Contains(name, error.Message);
        Assert.Equal(2, game.Components.Inspect(game.World).Unregistered.Count);
    }

    [Fact]
    public void SavingRejectsUnreadableMembersAndWorldReferencesWithContext()
    {
        static void Reject<T>(T value, string member) where T : notnull
        {
            var game = new Demo();
            game.Components.Register<T>("test.unsafe");
            game.World.Spawn("owner").Add(value);
            var error = Assert.Throws<InvalidDataException>(() => game.SaveSnapshot());
            Assert.Contains("test.unsafe", error.Message);
            Assert.Contains(member, error.Message, StringComparison.OrdinalIgnoreCase);
        }
        Reject(new Lossy { Collected = true }, "collected");
        Reject(new Lossy(), "collected");
        Reject(new Target(new World().Spawn("other")), "owner");
        Reject(new Context(new World()), "world");
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void InspectionAndSavingNameTheEntityAndComponentWithInvalidNumbers(float value)
    {
        var game = new Demo();
        game.Components.Register<CircleBody2D>("test.circle");
        game.World.Spawn("pilot").Add(new CircleBody2D(new(value, 0), 1));
        foreach (var ex in new[]
        {
            Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()),
            Assert.Throws<InvalidDataException>(() => game.Components.Inspect(game.World))
        })
        {
            Assert.Contains("pilot", ex.Message);
            Assert.Contains("test.circle", ex.Message);
        }
    }

    [Fact]
    public void ResourceCannotOptIntoNonFiniteNumbers()
    {
        var game = new Demo();
        game.Components.RegisterResource<Reading>("test.reading");
        game.World.AddResource(new Reading(double.NaN));
        Assert.Contains("test.reading", Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
        Assert.Contains("test.reading", Assert.Throws<InvalidDataException>(() =>
            game.Components.Inspect(game.World)).Message);
    }

    [Fact]
    public void UnsupportedSchemaFailsBeforeRegistrationAndDoesNotReserveName()
    {
        var registry = new ComponentRegistry();
        var error = Assert.Throws<ArgumentException>(() => registry.Register<TileMap2D>("test.map"));
        Assert.Contains("test.map", error.Message);
        Assert.Throws<ArgumentException>(() => registry.RegisterResource<TileMap2D>("test.map"));
        registry.Register<int>("test.map");
        Assert.Single(registry.Describe());
    }

    [Fact]
    public void ImpossibleSchemasAreRejectedEvenWhenTheExporterDoesNotThrow()
    {
        var registry = new ComponentRegistry();
        Assert.Contains("test.action", Assert.Throws<ArgumentException>(
            () => registry.Register<Action>("test.action")).Message);
        Assert.Contains("test.callback", Assert.Throws<ArgumentException>(
            () => registry.RegisterResource<Callback>("test.callback")).Message);
        Assert.Equal(0, registry.Count);
    }

    [Fact]
    public void MissingDefaultMembersAndDuplicateKeysCannotSilentlyChangeState()
    {
        var game = new Demo();
        game.Components.RegisterResource<Counter>("test.counter");
        game.World.AddResource(new Counter());
        string hash = game.StateHash();
        string source = Encoding.UTF8.GetString(game.SaveSnapshot());
        foreach (var malformed in new[]
        {
            source.Replace("\"value\":0", ""),
            source.Replace("\"value\":0", "\"value\":0,\"value\":0"),
            source.Replace("\"tick\":0", "\"tick\":42,\"tick\":0"),
            source.Replace("\"test.flag\":1", "\"test.flag\":1,\"test.flag\":1"),
            source.Replace("\"order\":2", "\"order\":1,\"order\":2")
        })
        {
            Assert.NotEqual(source, malformed);
            Assert.Throws<InvalidDataException>(() => game.RestoreSnapshot(Encoding.UTF8.GetBytes(malformed)));
            Assert.Equal(hash, game.StateHash());
        }
    }

    [Fact]
    public void BadSnapshotsLeaveTheExistingWorldTickAndHashIntact()
    {
        var game = new Demo();
        var snapshot = game.SaveSnapshot();
        game.Step(1);
        game.World.SetResource(new Flag(false));
        var original = game.World;
        string hash = game.StateHash();
        void Invalid(Action<JsonNode> corrupt)
        {
            var json = JsonNode.Parse(snapshot)!;
            corrupt(json);
            Assert.Throws<InvalidDataException>(() => game.RestoreSnapshot(JsonSerializer.SerializeToUtf8Bytes(json)));
            Assert.Same(original, game.World);
            Assert.Equal(hash, game.StateHash());
        }
        Invalid(s => s["format"] = 2);
        Invalid(s => s["tick"] = -1);
        Invalid(s => s["types"]!["test.points"] = 2);
        Invalid(s => s["types"]!["test.flag"] = 0);
        Invalid(s => s["types"]!.AsObject().Remove("test.flag"));
        Invalid(s => s["types"]!["test.ghost"] = 1);
        Invalid(s => s["resources"]!["test.missing"] = 1);
        Invalid(s => s["entities"]![1]!["components"]!["test.unknown"] = 1);
        Invalid(s => s["entities"]![1]!["id"] = "z");
        Invalid(s => s["entities"]![1]!["order"] = 0);
        Invalid(s => s["entities"]![0]!["order"] = -1);
        Invalid(s => s["nextOrder"] = 2);
        Invalid(s => s.AsObject().Remove("nextOrder"));
        Invalid(s => s.AsObject().Remove("resources"));
        Invalid(s => s["entities"]![1]!.AsObject().Remove("components"));
        Invalid(s => s["entities"]![1]!["components"]!["test.points"]!.AsObject().Remove("value"));
        Invalid(s => s["resources"]!["test.flag"] = null);
        Invalid(s => s["entities"]![0] = null);
    }

    [Fact]
    public void RestoreIsRejectedDuringUpdatesAndQueriesAndGuardsRecover()
    {
        var game = new Demo();
        var bytes = game.SaveSnapshot();
        game.DuringUpdate = () => game.RestoreSnapshot(bytes);
        Assert.Throws<InvalidOperationException>(() => game.Step(0));
        Assert.Throws<InvalidOperationException>(() => game.World.ForEach<Points>(
            (Entity _, ref Points points) => game.RestoreSnapshot(bytes)));
        game.RestoreSnapshot(bytes);
        Assert.Equal(bytes, game.SaveSnapshot());
    }
}
