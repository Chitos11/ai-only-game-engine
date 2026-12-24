using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tests;

public class RandomStreamTests
{
    private sealed class Pawn
    {
        public int X;
        public int Score;
        public string Result = "running";
    }

    private sealed class Trial : Simulation<int>
    {
        public static void RegisterComponents(ComponentRegistry registry)
        {
            registry.Register<Pawn>("test.pawn");
            RandomStreams.Register(registry);
        }

        public Trial(long seed) : base(60)
        {
            RegisterComponents(Components);
            World.AddResource(new RandomStreams(seed));
            World.Spawn("player").Add(new Pawn());
        }

        public RandomStreams Rules => World.GetResource<RandomStreams>();
        public Pawn Player => World.Find("player").Get<Pawn>();
        public override bool Finished => Player.Result != "running";

        protected override void Update(int input)
        {
            Player.X += input + Rules.GetStream("spawn").NextInt(-3, 4);
            if (Tick % 3 == 0) Player.Score += Rules.GetStream("loot").NextInt(0, 10);
            if (Tick == 119)
                Player.Result = Rules.GetStream("result").NextInt(0, 2) == 0 ? "won" : "lost";
        }
    }

    private static uint[] Draw(RandomStreams.Stream stream, int count) =>
        Enumerable.Range(0, count).Select(_ => stream.NextUInt32()).ToArray();

    [Fact]
    public void Xoshiro128StarStarFromKnownState()
    {
        var game = new Trial(0);
        var json = JsonNode.Parse(game.SaveSnapshot())!;
        json["resources"]!["engine.random"]!["streams"]!["loot"] = new JsonArray(1, 2, 3, 4);
        game.RestoreSnapshot(JsonSerializer.SerializeToUtf8Bytes(json));
        Assert.Equal([11520u, 0, 5927040, 70819200, 2031721883, 1637235492, 1287239034, 3734860849],
            Draw(game.Rules.GetStream("loot"), 8));
    }

    [Fact]
    public void InitialWordsAndFirstDrawsMatchSeedAndNameVectors()
    {
        // The two supplied loot state vectors are reached after four draws.
        // Check the SplitMix64 words separately, before xoshiro128** advances.
        var zero = new RandomStreams(0).GetStream("loot");
        Assert.Equal([2226068029u, 3832047415, 2890690062, 2011755929], zero.GetState());
        Assert.Equal([756176787u, 959176311, 2514808088, 1265848830], Draw(zero, 4));
        Assert.Equal([2686941797u, 1057907019, 58362692, 513037693], zero.GetState());

        var loot = new RandomStreams(42).GetStream("loot");
        Assert.Equal([2527730873u, 3454212091, 4123405323, 168177141], loot.GetState());
        Assert.Equal([1973129106u, 2499013716, 2500079986, 1872294921], Draw(loot, 4));
        Assert.Equal([1397912383u, 722820091, 3997272435, 1404846378], loot.GetState());
        Assert.Equal([1763287831u, 2818402380, 4155736261, 2124852461],
            Draw(new RandomStreams(42).GetStream("spawn"), 4));
        Assert.Equal([479109731u, 3578561079, 1583598636, 2862370052],
            Draw(new RandomStreams(9_007_199_254_740_991).GetStream("loot"), 4));
    }

    [Fact]
    public void IntegerFloatAndFisherYatesVectorsStartFromFreshStreams()
    {
        var integers = new RandomStreams(42).GetStream("loot");
        Assert.Equal([1, 1, -4, 1, 4, 1, 3, 1, -3, 6],
            Enumerable.Range(0, 10).Select(_ => integers.NextInt(-5, 10)));
        var fractions = new RandomStreams(42).GetStream("loot");
        Assert.Equal([7707535f, 9761772f, 9765937f, 7313652f],
            Enumerable.Range(0, 4).Select(_ => fractions.NextFloat() * (1 << 24)));
        var items = Enumerable.Range(0, 10).ToArray();
        new RandomStreams(42).GetStream("loot").Shuffle(items);
        Assert.Equal([7, 5, 8, 4, 1, 3, 0, 2, 9, 6], items);
    }

    [Fact]
    public void IntegerRangesUseWideArithmeticAndRejectTheLowTail()
    {
        var stream = new RandomStreams(42).GetStream("loot");
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.NextInt(1, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => stream.NextInt(int.MaxValue, int.MinValue));
        Assert.Equal(-174354542, stream.NextInt(int.MinValue, int.MaxValue));
        Assert.Equal(0, stream.NextInt(0, 1));
        Assert.Equal(2500079986u, stream.NextUInt32());

        // Width 2^31 + 1 rejects the first word (1973129106) and uses the second.
        var wide = new RandomStreams(42).GetStream("loot");
        Assert.Equal(-1795953581, wide.NextInt(int.MinValue, 1));
        Assert.Equal(2500079986u, wide.NextUInt32());
    }

    [Fact]
    public void OnlySafeIntegerSeedsAndAsciiStreamNamesAreValid()
    {
        foreach (long seed in new[] { long.MinValue, -1, 9_007_199_254_740_992, long.MaxValue })
            Assert.Throws<ArgumentOutOfRangeException>(() => new RandomStreams(seed));
        var streams = new RandomStreams(0);
        foreach (string name in new[] { "", " ", "A", "xY", "0x", "_x", "a-b", "a b", "a\n", "a.1", "é", "a٣" })
            Assert.ThrowsAny<ArgumentException>(() => streams.GetStream(name));
        Assert.Throws<ArgumentNullException>(() => streams.GetStream(null!));
        streams.GetStream("a");
        streams.GetStream("loot_2");
    }

    [Fact]
    public void HandlesShareOneSequenceAndIgnoreOtherStreamsAndCreationOrder()
    {
        var first = new Trial(42);
        var second = new Trial(42);
        var loot = first.Rules.GetStream("loot");
        var same = first.Rules.GetStream("loot");
        var spawn = first.Rules.GetStream("spawn");
        var reverseSpawn = second.Rules.GetStream("spawn");
        var reverseLoot = second.Rules.GetStream("loot");

        var start = loot.NextUInt32();
        var positions = Draw(spawn, 1000);
        var next = same.NextUInt32();
        var control = new RandomStreams(42).GetStream("loot");
        Assert.Equal(Draw(control, 2), new[] { start, next });

        // Reverse first draws as well as lookups. State is created lazily.
        Assert.Equal(positions, Draw(reverseSpawn, 1000));
        Assert.Equal(new[] { start, next }, Draw(reverseLoot, 2));
        Assert.Equal(Draw(reverseLoot, 32), Draw(loot, 32));
        Assert.Equal(first.StateHash(), second.StateHash());
    }

    [Fact]
    public void OnlyDrawingAddsAStreamToTheHash()
    {
        var game = new Trial(42);
        var initial = game.StateHash();
        Assert.NotEqual(initial, new Trial(43).StateHash());
        var loot = game.Rules.GetStream("loot");
        _ = loot.GetState();
        loot.Shuffle(Array.Empty<int>());
        loot.Shuffle(new List<int> { 1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => loot.NextInt(7, 7));
        Assert.Equal(initial, game.StateHash());

        loot.NextUInt32();
        var after = game.StateHash();
        Assert.NotEqual(initial, after);
        loot.GetState()[0] = 0;
        Assert.Equal(after, game.StateHash());
        var resource = game.Components.Inspect(game.World).Resources["engine.random"];
        Assert.Equal(loot.GetState(), resource.GetProperty("streams").GetProperty("loot").Deserialize<uint[]>());
    }

    [Fact]
    public void PresentationDrawsDoNotAffectAnyGameTick()
    {
        var control = new Trial(42);
        var game = new Trial(42);
        var effects = new RandomStreams(42).GetStream("spawn");
        for (int tick = 1; tick <= 120; tick++)
        {
            for (int i = 0; i < tick; i++) effects.NextFloat();
            control.Step(tick % 5);
            game.Step(tick % 5);
            Assert.Equal(control.StateHash(), game.StateHash());
        }
    }

    [Fact]
    public void RestoreAndRewindMatchEverySubsequentTickIncludingNewStreams()
    {
        var game = new Trial(42);
        const int checkpoint = 53;
        for (int tick = 1; tick <= checkpoint; tick++) game.Step(tick % 5);
        var saved = game.SaveSnapshot();
        var hashes = new List<string> { game.StateHash() };
        for (int tick = checkpoint + 1; tick <= 120; tick++)
        {
            game.Step(tick % 5);
            hashes.Add(game.StateHash());
        }
        Assert.True(game.Finished);
        var final = (game.Player.X, game.Player.Score, game.Player.Result);
        foreach (var target in new[] { new Trial(7), game })
        {
            target.RestoreSnapshot(saved);
            Assert.Equal(42, target.Rules.Seed);
            Assert.Equal(checkpoint, target.Tick);
            Assert.Equal(hashes[0], target.StateHash());
            for (int tick = checkpoint + 1; tick <= 120; tick++)
            {
                target.Step(tick % 5);
                Assert.Equal(hashes[tick - checkpoint], target.StateHash());
            }
            Assert.Equal(final, (target.Player.X, target.Player.Score, target.Player.Result));
        }
    }

    [Theory]
    [InlineData(-1L, "loot", "[1,2,3,4]")]
    [InlineData(9_007_199_254_740_992L, "loot", "[1,2,3,4]")]
    [InlineData(42L, "Loot", "[1,2,3,4]")]
    [InlineData(42L, "loot", "[0,0,0,0]")]
    [InlineData(42L, "loot", "[1,2,3]")]
    [InlineData(42L, "loot", "[1,2,3,4,5]")]
    [InlineData(42L, "loot", "null")]
    public void InvalidRandomStateCannotReplaceTheLiveWorld(long seed, string name, string words)
    {
        var game = new Trial(42);
        game.Step(1);
        var hash = game.StateHash();
        var json = JsonNode.Parse(game.SaveSnapshot())!;
        var resource = json["resources"]!["engine.random"]!;
        resource["seed"] = seed;
        resource["streams"]![name] = JsonNode.Parse(words);
        Assert.Throws<InvalidDataException>(() => game.RestoreSnapshot(JsonSerializer.SerializeToUtf8Bytes(json)));
        Assert.Equal(hash, game.StateHash());
    }

    [Fact]
    public void CliDescribesSeedAndInspectsOnlyUsedStreams()
    {
        var cli = new GameCli<Trial, int>
        {
            DefaultScene = "trial",
            Load = _ => new Trial(42),
            RegisterComponents = Trial.RegisterComponents,
            Inspect = (trial, _) => trial.Player
        };
        JsonElement Resources(params string[] args)
        {
            using var output = new StringWriter();
            Assert.Equal(0, cli.Run(args, output));
            using var doc = JsonDocument.Parse(output.ToString());
            return doc.RootElement.GetProperty("resources").Clone();
        }
        var schema = Assert.Single(Resources("describe").EnumerateArray());
        Assert.Equal("engine.random", schema.GetProperty("name").GetString());
        var fields = schema.GetProperty("schema").GetProperty("properties");
        Assert.True(fields.TryGetProperty("seed", out _));
        Assert.True(fields.TryGetProperty("streams", out _));
        var start = Resources("inspect").GetProperty("engine.random");
        Assert.Equal(42, start.GetProperty("seed").GetInt64());
        Assert.Empty(start.GetProperty("streams").EnumerateObject());
        var used = Resources("inspect", "--ticks", "1").GetProperty("engine.random").GetProperty("streams");
        Assert.Equal(4, used.GetProperty("loot").GetArrayLength());
        Assert.Equal(4, used.GetProperty("spawn").GetArrayLength());
        Assert.False(used.TryGetProperty("result", out _));
    }
}
