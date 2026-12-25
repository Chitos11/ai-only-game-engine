using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;
using Relay;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public sealed class SnapshotParityTests
{
    private sealed class Probe() : Simulation<int>(60)
    {
        protected override void Update(int input) { }
    }

    private static string Data(string folder, string name) => Path.Combine(AppContext.BaseDirectory, folder, name + ".json");

    [Theory]
    [InlineData("data", "win", 535)]
    [InlineData("data", "hit", 56)]
    [InlineData("sunpost", "win", 410)]
    [InlineData("sunpost", "fall", 103)]
    [InlineData("skyway", "win", 380)]
    [InlineData("skyway", "fall", 87)]
    public void EveryReplayTickMatchesFormatOne(string folder, string name, int expected)
    {
        void Compare<T>(Simulation<T> game) where T : struct
        {
            var old = new ReferenceSnapshot(game.Components);
            void Check()
            {
                var bytes = old.Save(game);
                Assert.Equal(bytes, game.SaveSnapshot());
                Assert.Equal(Simulation<T>.HashSnapshot(bytes), game.StateHash());
            }
            Check();
            foreach (var segment in GameJson.Read<Segment<T>[]>(Data(folder, name)))
                for (int i = 0; i < segment.Ticks && !game.Finished; ++i)
                {
                    game.Step(segment.Input);
                    Check();
                }
            Assert.Equal(expected, game.Tick);
        }

        string scene = Data(folder, "level");
        if (folder == "data") Compare(RelayGame.Load(scene));
        else if (folder == "sunpost") Compare(CourierGame.Load(scene));
        else Compare(SkyGame.Load(scene));
    }

    private readonly record struct Stats(int Health, bool Alive);

    [Fact]
    public void SavingAllocatesLessForEachSampleAndAtMostAQuarterForOneThousandEntities()
    {
        static long Cost(Func<byte[]> save)
        {
            for (int i = 0; i < 5; ++i) save();
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 12; ++i) save();
            return (GC.GetAllocatedBytesForCurrentThread() - start) / 12;
        }
        static void Compare<T>(Simulation<T> game, int factor = 1)
        {
            var old = new ReferenceSnapshot(game.Components);
            Assert.Equal(old.Save(game), game.SaveSnapshot());
            long before = Cost(() => old.Save(game)), after = Cost(game.SaveSnapshot);
            Assert.True(after < before && after * factor <= before, $"{typeof(T).Name}: {before} -> {after} B");
        }

        var probe = new Probe();
        probe.Components.Register<Stats>("game.stats");
        probe.Components.Register<Vector2>("game.position");
        for (int i = 0; i < 1000; i++)
            probe.World.Spawn($"e{i}").Add(new Stats(i, true)).Add(new Vector2(i, -i));
        Compare(probe, 4);
        Compare(RelayGame.Load(Data("data", "level")));
        Compare(CourierGame.Load(Data("sunpost", "level")));
        Compare(SkyGame.Load(Data("skyway", "level")));
    }

    private enum Mode { FirstChoice, SecondChoice }
    private sealed record Pair(Mode Z, Mode A);

    [Fact]
    public void AFailureWithinOneObjectNamesTheOriginalFirstMember()
    {
        var game = new Probe();
        game.Components.RegisterResource<Pair>("test.pair");
        game.World.AddResource(new Pair((Mode)42, (Mode)43));
        var old = new ReferenceSnapshot(game.Components);
        string expected = Assert.Throws<InvalidDataException>(() => old.Save(game)).Message;
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
    }

    private sealed record State([property: JsonPropertyName("한\"\\글"), JsonPropertyOrder(-5)] string? Text,
        Vector2 Z, Mode A, double[] Numbers, Stats? Optional);
    private sealed record Mixed(Dictionary<string, State?[]> Values, Token Extra);
    [JsonConverter(typeof(TokenConverter))]
    private readonly record struct Token(int Value);
    private sealed class TokenConverter : JsonConverter<Token>
    {
        public override Token Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
            new(JsonElement.ParseValue(ref reader).GetProperty("z").GetInt32());

        public override void Write(Utf8JsonWriter writer, Token value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteNumber("z", value.Value);
            writer.WriteStartObject("A");
            writer.WriteString("한글", "<\t>");
            writer.WriteBoolean("a", true);
            writer.WriteEndObject();
            writer.WriteEndObject();
        }
    }

    [Fact]
    public void SeededValuesNestedKeysAndCustomConvertersMatchEvenAfterMutations()
    {
        var game = new Probe();
        game.Components.RegisterResource<Mixed>("game.map", 4);
        game.Components.Register<State>("game.z");
        game.Components.Register<Token>("game.a");
        game.Components.Register<int>("game.unused");
        var random = new Random(288);
        var old = new ReferenceSnapshot(game.Components);
        game.World.AddResource(new Mixed([], new(1)));
        for (int i = 0; i < 1000; i++)
        {
            var value = new State(i % 3 == 0 ? null : $"한글🌞 / + \"\n\\<>& {i}",
                new Vector2(random.NextSingle(), -random.NextSingle()), (Mode)(i % 2),
                [double.Epsilon, -double.MaxValue, -0.0, Math.ScaleB(random.NextDouble(), random.Next(-900, 900))],
                i % 5 == 0 ? null : new Stats(random.Next(), true));
            game.World.Spawn("x\"한글").Add(value).Add(new Token(i));
            var map = new Dictionary<string, State?[]> { ["z"] = [null], ["\t\"\\&한글"] = [value, null], ["A"] = [] };
            game.World.SetResource(new Mixed(map, new Token(i)));
            game.Step(0);
            var expected = old.Save(game);
            var saved = game.SaveSnapshot();
            Assert.Equal(expected, saved);
            value.Numbers[0] = random.NextDouble();
            Assert.Equal(old.Save(game), game.SaveSnapshot());
            Assert.Equal(expected, saved);
            game.World.Remove("x\"한글");
        }
    }

    private sealed class Hidden { public int Points { get; internal set; } }
    private class Parent;
    private sealed class Child : Parent;
    private class Link { public Link? Next { get; set; } }
    private sealed class Chain { public Chain? Next { get; set; } }

    [Theory]
    [InlineData(false, 60)]
    [InlineData(true, 62)]
    public void DepthIncludesTheFormatEnvelopeAndPreservesSerializerErrors(bool resource, int limit)
    {
        var game = new Probe();
        var node = new Chain();
        if (resource)
        {
            game.Components.RegisterResource<Chain>("test.chain");
            game.World.AddResource(node);
        }
        else
        {
            game.Components.Register<Chain>("test.chain");
            game.World.Spawn("chain").Add(node);
        }
        var old = new ReferenceSnapshot(game.Components);
        for (int i = 1; i < limit; i++) node = node.Next = new Chain();
        var last = node;
        Assert.Equal(old.Save(game), game.SaveSnapshot());
        for (int i = limit; i < 65; i++)
        {
            node = node.Next = new Chain();
            var expected = Record.Exception(() => old.Save(game));
            var actual = Record.Exception(() => game.SaveSnapshot());
            Assert.NotNull(expected);
            Assert.Equal(expected.GetType(), actual?.GetType());
            Assert.Equal(expected.Message, actual!.Message);
        }
        last.Next = null;
        Assert.Equal(old.Save(game), game.SaveSnapshot());
    }

    [Fact]
    public void PreflightPreservesMessagesAndOrderAndRecoversAfterFailure()
    {
        var game = new Probe();
        game.Components.Register<Hidden>("test.hidden");
        game.Components.Register<Parent>("test.parent");
        game.Components.Register<Dictionary<string, int>>("test.map");
        game.Components.Register<Link>("test.link");
        var cycle = new Link();
        cycle.Next = cycle;
        game.World.Spawn("one").Add(1).Add(new Hidden()).Add<Parent>(new Child());
        game.World.Spawn("two").Add(new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)).Add(cycle);
        game.World.AddResource("x");
        string path = "value" + string.Concat(Enumerable.Repeat(".next", 64));
        string expected = "Unregistered entity 'one' component 'Int32'. " +
            "entity 'one' component: test.hidden.points has no public setter, writable field or matching constructor argument. " +
            $"entity 'one' component 'test.parent': value declares '{typeof(Parent)}' but contains '{typeof(Child)}'. " +
            $"entity 'two' component 'test.map': value has a non-default comparer for '{typeof(Dictionary<string, int>)}'. " +
            $"entity 'two' component 'test.link': {path} exceeds the snapshot depth limit. Unregistered resource 'String'.";
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => game.StateHash()).Message);
        game.World.Remove("one");
        game.World.Remove("two");
        game.Components.RegisterResource<string>("test.text");
        game.Components.Register<float>("test.z");
        game.Components.Register<double>("test.a");
        var old = new ReferenceSnapshot(game.Components);
        game.World.Spawn("bad").Add(float.NaN).Add(double.NaN);
        Assert.Equal(Assert.Throws<InvalidDataException>(() => old.Save(game)).Message,
            Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
        game.World.Remove("bad");
        game.World.Spawn("good").Add(0.1f).Add(double.Epsilon);
        Assert.Equal(old.Save(game), game.SaveSnapshot());
    }

    [Fact]
    public void SerializationFailsInAttachmentOrderBeforeResourcesAndRecovers()
    {
        foreach (bool zFirst in new[] { true, false })
        {
            var game = new Probe();
            game.Components.Register<double>("test.a");
            game.Components.Register<float>("test.z");
            game.Components.RegisterResource<double>("test.resource");
            game.World.AddResource(double.NaN);
            var first = game.World.Spawn("first");
            if (zFirst) first.Add(float.NaN).Add(double.NaN);
            else first.Add(double.NaN).Add(float.NaN);
            game.World.Spawn("second").Add(double.NaN);
            var old = new ReferenceSnapshot(game.Components);

            void Check(string owner)
            {
                string expected = Assert.Throws<InvalidDataException>(() => old.Save(game)).Message;
                Assert.Contains(owner, expected);
                Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => game.SaveSnapshot()).Message);
                Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => game.StateHash()).Message);
            }

            Check(zFirst ? "'first' component 'test.z'" : "'first' component 'test.a'");
            game.World.ForEach<float>((Entity _, ref float x) => x = 1);
            game.World.ForEach<double>((Entity e, ref double x) => { if (e == first) x = 2; });
            Check("'second' component 'test.a'");
            game.World.ForEach<double>((Entity _, ref double x) => x = 3);
            Check("resource 'test.resource'");
            game.World.SetResource(4d);
            var bytes = old.Save(game);
            Assert.Equal(bytes, game.SaveSnapshot());
            Assert.Equal(Simulation<int>.HashSnapshot(bytes), game.StateHash());
        }
    }

    [Fact]
    public void IndependentGamesCanSaveConcurrently()
    {
        Parallel.For(0, 8, index =>
        {
            var game = new Probe();
            game.Components.RegisterResource<Vector2>("game.point");
            game.World.AddResource(new Vector2(index, -index));
            var old = new ReferenceSnapshot(game.Components);
            for (int i = 0; i < 100; ++i)
            {
                game.Step(0);
                Assert.Equal(old.Save(game), game.SaveSnapshot());
            }
        });
    }
}
