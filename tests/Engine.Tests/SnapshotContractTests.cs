using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.ThreeD;
using Engine.TwoD;

namespace Engine.Tests;

public class SnapshotContractTests
{
    private sealed class Probe() : Simulation<int>(60)
    {
        protected override void Update(int input) { }
    }

    private class Hidden
    {
        private int _hp = 10;
        public void Damage() => _hp--;
    }

    private sealed class Inherited : Hidden;
    private sealed class ReadOnly
    {
        private readonly int _count = 3;
        public int Count => _count;
    }

    private sealed record Slot<T>(T Value);
    private sealed class Bag : List<int> { public int Extra; }
    private sealed class Inventory<T> : Queue<T>;
    private sealed class Cached
    {
        [JsonIgnore] private int _cache;
        [JsonIgnore] public int Hits { get; private set; }
        [JsonPropertyName("score")] public int Points { get; init; }
        public int Compute() { Hits++; return _cache = Points * 2; }
    }

    private interface IShape { int X { get; } }
    private abstract class Figure { public int X { get; set; } }
    private class Shape : Figure, IShape;
    private sealed class Circle : Shape { public int Radius { get; set; } = 3; }

    private static void Reject<T>(T value, string expected, bool resource = false, string? actual = null)
        where T : notnull
    {
        var game = new Probe();
        if (resource)
        {
            game.Components.RegisterResource<T>("test.state");
            game.World.AddResource(value);
        }
        else
        {
            game.Components.Register<T>("test.state");
            game.World.Spawn("owner").Add(value);
        }
        Assert.Empty(game.Components.Inspect(game.World).Unregistered);
        var error = Assert.Throws<InvalidDataException>(() => game.SaveSnapshot());
        Assert.Contains("test.state", error.Message);
        Assert.Contains(expected, error.Message);
        if (actual != null) Assert.Contains(actual, error.Message);
        Assert.Equal(error.Message, Assert.Throws<InvalidDataException>(() => game.StateHash()).Message);
    }

    [Fact]
    public void PrivateStateCannotDisappearWhenSaving()
    {
        var hidden = new Hidden();
        hidden.Damage();
        Reject(hidden, "_hp");
        Reject(new ReadOnly(), "_count");
        Reject(new Inherited(), "_hp");
        Reject(new Slot<Hidden>(hidden), "_hp", resource: true);
        Reject(new List<Hidden> { hidden }, "_hp");
    }

    [Fact]
    public void SaveOnlyChecksDoNotBlockReadingAnExistingFormatOneDocument()
    {
        var game = new Probe();
        game.Components.RegisterResource<Hidden>("test.hidden");
        game.RestoreSnapshot("""
            {"format":1,"tick":2,"nextOrder":0,"types":{"test.hidden":1},
             "entities":[],"resources":{"test.hidden":{}}}
            """u8);
        Assert.Equal(2, game.Tick);
        Assert.True(game.Components.Inspect(game.World).Resources.ContainsKey("test.hidden"));
        Assert.Contains("_hp", Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
    }

    [Fact]
    public void IgnoredCachesAndRenamedAutoPropertiesRoundTrip()
    {
        var game = new Probe();
        game.Components.RegisterResource<Cached>("test.cached");
        var value = new Cached { Points = 8 };
        Assert.Equal(16, value.Compute());
        game.World.AddResource(value);
        var bytes = game.SaveSnapshot();
        game.RestoreSnapshot(bytes);
        var copy = game.World.GetResource<Cached>();
        Assert.Equal(0, copy.Hits);
        Assert.Equal(16, copy.Compute());
        Assert.Equal(bytes, game.SaveSnapshot());
    }

    [Fact]
    public void EveryComponentAndResourceMustMatchItsRegistration()
    {
        Reject<Shape>(new Circle(), nameof(Shape), actual: nameof(Circle));
        Reject<Shape>(new Circle(), nameof(Shape), resource: true, actual: nameof(Circle));
        var game = new Probe();
        game.Components.Register<Shape>("test.shape");
        game.World.Spawn("first").Add(new Shape());
        game.World.Spawn("second").Add<Shape>(new Circle());
        Assert.Contains("second", Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
    }

    [Fact]
    public void MembersAndCollectionElementsCannotLoseDerivedState()
    {
        Reject(new Slot<Shape>(new Circle()), nameof(Shape), actual: nameof(Circle));
        Reject(new List<Shape> { new(), new Circle() }, nameof(Shape), actual: nameof(Circle));
        Reject(new Dictionary<string, Shape> { ["c"] = new Circle() }, nameof(Shape), actual: nameof(Circle));
        Reject(new Slot<List<Shape[]>>([[new Circle()]]), nameof(Shape), actual: nameof(Circle));
        Reject(new Slot<Shape[]>(new Circle[0]), "Shape[]", actual: "Circle[]");
        Reject(new Slot<HashSet<Shape>>([new Circle()]), nameof(Shape), actual: nameof(Circle));
    }

    [Fact]
    public void NonConcreteMembersFailAtSaveEvenWhenInspectable()
    {
        Reject(new Slot<IShape>(new Circle()), nameof(IShape), actual: nameof(Circle));
        Reject(new Slot<Figure>(new Circle()), nameof(Figure), actual: nameof(Circle));
        Reject<IShape>(new Circle(), nameof(IShape), resource: true, actual: nameof(Circle));
        Reject(new Slot<IShape?>(null), nameof(IShape));
    }

    [Fact]
    public void CollectionInternalsAndNullableValuesDoNotCountAsLostState()
    {
        var game = new Probe();
        game.Components.RegisterResource<Dictionary<string, List<Shape>>>("test.shapes");
        game.World.AddResource(new Dictionary<string, List<Shape>> { ["a"] = [new Shape { X = 7 }] });
        game.Components.Register<HashSet<decimal?>>("test.numbers");
        game.World.Spawn("set").Add(new HashSet<decimal?> { 1.5m, null });
        var bytes = game.SaveSnapshot();
        game.RestoreSnapshot(bytes);
        Assert.Equal(7, game.World.GetResource<Dictionary<string, List<Shape>>>()["a"][0].X);
        Assert.Contains(1.5m, game.World.Find("set").Get<HashSet<decimal?>>());
    }

    [Fact]
    public void CollectionSubclassesCannotLoseExtraState()
    {
        var bag = new Bag { Extra = 9 };
        bag.Add(1);
        Reject(bag, nameof(Bag));
        Reject<List<int>>(bag, nameof(Bag), resource: true);
        Reject(new Slot<Inventory<int>>(new Inventory<int>()), "Inventory");
    }

    [Fact]
    public void UnsupportedCollectionsAreRejectedBeforeWriting()
    {
        Reject(new Stack<int>([1, 2]), "Stack", resource: true);
        Reject(new List<LinkedList<int>>(), "LinkedList");
        Reject(new Slot<SortedSet<int>>(new SortedSet<int> { 2 }), "SortedSet");
        Reject(new System.Collections.ArrayList { 1 }, "ArrayList");
    }

    [Fact]
    public void JsonCollectionsWithoutIEnumerableAlsoRequireExplicitSupport()
    {
        Reject(new ReadOnlyMemory<int>([1, 2]), "ReadOnlyMemory", resource: true);
        Reject(new Slot<Memory<int>>(new Memory<int>([3])), "Memory");
    }

    [Fact]
    public void ByteBuffersCannotBypassTheCollectionCheckViaBase64()
    {
        Reject(new ReadOnlyMemory<byte>([1, 2]), "ReadOnlyMemory");
        Reject(new Memory<byte>([3]), "Memory");
    }

    [Fact]
    public void NonDefaultComparersCannotSilentlyChangeAfterRestore()
    {
        Reject(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["a"] = 1 },
            "Dictionary", resource: true, actual: "comparer");
        Reject(new SortedDictionary<int, string>(Comparer<int>.Create((a, b) => b.CompareTo(a))),
            "SortedDictionary", actual: "comparer");
        Reject(new Slot<HashSet<string>[]>([new(), new(StringComparer.OrdinalIgnoreCase)]),
            "HashSet", actual: "comparer");
    }

    [Fact]
    public void EverySupportedCollectionRoundTripsWithDefaultComparison()
    {
        var game = new Probe();
        game.Components.RegisterResource<Dictionary<string, List<int[]>>>("test.inventory");
        game.Components.Register<SortedDictionary<string, Queue<int>>>("test.orders");
        game.Components.Register<HashSet<string>>("test.tags");
        game.World.AddResource(new Dictionary<string, List<int[]>> { ["bag"] = [[3, 1], [2]] });
        game.World.Spawn("owner")
            .Add(new SortedDictionary<string, Queue<int>> { ["pending"] = new([7, 4, 6]) })
            .Add(new HashSet<string>(EqualityComparer<string>.Default) { "tag", "TAG" });
        var saved = game.SaveSnapshot();
        game.RestoreSnapshot(saved);
        Assert.Equal(saved, game.SaveSnapshot());
        var inventory = game.World.GetResource<Dictionary<string, List<int[]>>>();
        Assert.Equal([3, 1], inventory["bag"][0]);
        var owner = game.World.Find("owner");
        Assert.Equal([7, 4, 6], owner.Get<SortedDictionary<string, Queue<int>>>()["pending"]);
        Assert.True(owner.Get<HashSet<string>>().SetEquals(["tag", "TAG"]));
    }

    [Fact]
    public void LegacyCollectionFilesStillLoadAndInspect()
    {
        var game = new Probe();
        game.Components.RegisterResource<Bag>("test.bag");
        game.RestoreSnapshot("""
            {"format":1,"tick":2,"nextOrder":0,"types":{"test.bag":1},
             "entities":[],"resources":{"test.bag":[2,3]}}
            """u8);
        Assert.Equal([2, 3], game.World.GetResource<Bag>());
        var data = game.Components.Inspect(game.World).Resources["test.bag"];
        Assert.Equal("[2,3]", data.GetRawText());
        Assert.Contains(nameof(Bag), Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
    }

    [Fact]
    public void EngineBodiesCameraBoxAndVectorsRoundTrip()
    {
        var game = new Probe();
        game.Components.Register<CircleBody2D>("engine.circle2d");
        game.Components.Register<BoxBody2D>("engine.boxbody2d");
        game.Components.Register<BoxBody3D>("engine.boxbody3d");
        game.Components.Register<Box3D>("engine.box3d");
        game.Components.Register<Camera2D>("engine.camera2d");
        game.Components.Register<Vector2>("engine.vector2");
        game.Components.Register<Vector3>("engine.vector3");
        var center = new Vector3(1, 2, 3);
        var box = new Box3D(center, new(4, 5, 6));
        game.World.Spawn("all").Add(Vector2.UnitY).Add(center).Add(box)
            .Add(new BoxBody3D(center, box.Size) { Velocity = Vector3.UnitZ })
            .Add(new BoxBody2D(new(1, 2), new(3, 4)) { Velocity = Vector2.UnitX })
            .Add(new CircleBody2D(Vector2.One, 3, EdgeMode.Bounce))
            .Add(new Camera2D(new(320, 192)) { Zoom = 2, Rotation = .4f, Center = new(10, 20) });
        var bytes = game.SaveSnapshot();
        game.RestoreSnapshot(bytes);
        Assert.Equal(bytes, game.SaveSnapshot());
        var entity = game.World.Find("all");
        Assert.Equal(box, entity.Get<Box3D>());
        Assert.Equal(2, entity.Get<Camera2D>().Zoom);
        Assert.Equal(center, entity.Get<Vector3>());
        Assert.Equal(Vector2.UnitY, entity.Get<Vector2>());
    }
}
