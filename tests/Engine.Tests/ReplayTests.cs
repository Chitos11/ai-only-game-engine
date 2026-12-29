using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Engine.Core;
using Relay;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public class ReplayTests
{
    private const string Known = "7897a59328eccd5f6d5bddd165dd428cc2ba2150930471cb3cd905e83bd9ecfc";
    private static string Hash(string json) => SceneHash.Compute(Encoding.UTF8.GetBytes(json));

    [Fact]
    public void PinCanonicalSceneBytesAndKeepNonJsonBytesIntact()
    {
        Assert.Equal(Known, Hash("""{"a":1,"b":[true,null,"text",0]}"""));
        Assert.Equal(Known, Hash("\uFEFF{\r\n\"b\":[ true,null,\"t\\u0065xt\",-0.0 ],\"a\":1e0 }"));
        foreach (var encoding in new Encoding[] { Encoding.Unicode, Encoding.BigEndianUnicode,
                     Encoding.UTF32, new UTF32Encoding(true, true) })
        {
            byte[] wide = [.. encoding.Preamble, .. encoding.GetBytes("""{"b":[true,null,"text",0],"a":1}""")];
            Assert.Equal(Known, SceneHash.Compute(wide));
        }
        byte[] bytes = [0xef, 0xbb, 0xbf, 0, 255, 1];
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), SceneHash.Compute(bytes));
        Assert.NotEqual(SceneHash.Compute(bytes), SceneHash.Compute(bytes[3..]));
    }

    [Theory]
    [InlineData("1", "1.0")]
    [InlineData("0e-999", "-0.0")]
    [InlineData("0.0034000", "34E-4")]
    [InlineData("-10000000000000000000100", "-100000000000000000001e2")]
    [InlineData("10e9999999999999999999999", "1e10000000000000000000000")]
    [InlineData("""{"z":{"a":1,"b":[2,3]}}""", """{"z":{"b":[2.00,3e0],"a":1.0}}""")]
    public void EquivalentJsonHasOneHash(string a, string b) => Assert.Equal(Hash(a), Hash(b));

    [Theory]
    [InlineData("1", "\"1\"")]
    [InlineData("[1,2]", "[2,1]")]
    [InlineData("{}", """{"enabled":false}""")]
    [InlineData("9007199254740992", "9007199254740993")]
    [InlineData("1234567890123456789012345678901234567890", "1234567890123456789012345678901234567891")]
    [InlineData("0.12345678901234567890123456789012345", "0.12345678901234567890123456789012346")]
    [InlineData("1e-999999999999999999999", "0")]
    public void DistinctJsonStaysDistinct(string a, string b) => Assert.NotEqual(Hash(a), Hash(b));

    private const string Valid = """
        {"format":2,"engineVersion":"1","gameVersion":"2","tickRate":60,
         "sceneHash":"7897a59328eccd5f6d5bddd165dd428cc2ba2150930471cb3cd905e83bd9ecfc",
         "inputs":[{"ticks":1,"input":2}]}
        """;

    [Theory]
    [InlineData("format")]
    [InlineData("engineVersion")]
    [InlineData("gameVersion")]
    [InlineData("tickRate")]
    [InlineData("sceneHash")]
    [InlineData("inputs")]
    public void RequiredV2FieldsCannotBeAbsentOrNull(string field)
    {
        var json = JsonNode.Parse(Valid)!.AsObject();
        json.Remove(field);
        Reject(json.ToJsonString());
        json[field] = null;
        Reject(json.ToJsonString());
    }

    [Theory]
    [InlineData("\"format\":2", "\"format\":1")]
    [InlineData("\"format\":2", "\"format\":2,\"unknown\":0")]
    [InlineData("\"format\":2", "\"format\":2,\"format\":2")]
    [InlineData("\"format\":2", "\"format\":2,\"fo\\u0072mat\":2")]
    [InlineData("\"format\":2", "\"format\":2,\"\\uD800\":2")]
    [InlineData("\"format\":2", "\"format\":2,\"seed\":null")]
    [InlineData("\"format\":2", "\"format\":2,\"seed\":-1")]
    [InlineData("\"format\":2", "\"format\":2,\"seed\":9007199254740992")]
    [InlineData("\"tickRate\":60", "\"tickRate\":0")]
    [InlineData("\"ticks\":1", "\"ticks\":0")]
    [InlineData("\"ticks\":1", "\"ticks\":1,\"ticks\":1")]
    [InlineData("\"input\":2", "\"input\":2,\"extra\":3")]
    [InlineData("7897a5", "7897A5")]
    [InlineData("7897a5", "7897g5")]
    [InlineData("7897a5", "a")]
    public void InvalidV2IsRejected(string from, string to) => Reject(Valid.Replace(from, to));

    private static void Reject(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        Assert.Throws<InvalidDataException>(() => Replay<int>.Read(stream));
    }

    [Fact]
    public void WriteAndReadBothFormatsWithOptionalSeedAndCheckBadSegmentsOnWrite()
    {
        Segment<int>[] inputs = [new(2, 5), new(1, -2)];
        ReplayMetadata?[] headers = [null, new("1", "2", Known, 60), new("1", "2", Known, 60, 0)];
        foreach (var header in headers)
        {
            using var stream = new MemoryStream();
            new Replay<int>(inputs, header).Write(stream);
            stream.Position = 0;
            var loaded = Replay<int>.Read(stream);
            Assert.Equal(header == null ? 1 : 2, loaded.Format);
            Assert.Equal(header, loaded.Metadata);
            Assert.Equal(inputs, loaded.Inputs);
            Assert.Equal(header?.Seed != null, Encoding.UTF8.GetString(stream.ToArray()).Contains("\"seed\""));
        }
        Assert.Throws<InvalidDataException>(() => new Replay<int>([new(0, 1)]).Write(Stream.Null));
    }

    [Theory]
    [InlineData("data", "win", 535)]
    [InlineData("data", "hit", 56)]
    [InlineData("sunpost", "win", 410)]
    [InlineData("sunpost", "fall", 103)]
    [InlineData("skyway", "win", 380)]
    [InlineData("skyway", "fall", 87)]
    [InlineData("starter", "win", 120)]
    public void ConvertedV1PreservesEveryTickHash(string folder, string name, int last)
    {
        string root = Path.Combine(AppContext.BaseDirectory, folder);
        string scene = Path.Combine(root, "level.json");
        switch (folder)
        {
            case "data": Compare<Move>(() => RelayGame.Load(scene)); break;
            case "sunpost": Compare<Control>(() => CourierGame.Load(scene)); break;
            case "skyway": Compare<Drive>(() => SkyGame.Load(scene)); break;
            case "starter": Compare<Starter.Input>(() => new Starter.Demo(File.ReadAllText(scene))); break;
        }

        void Compare<T>(Func<Simulation<T>> load) where T : struct
        {
            string path = Path.Combine(root, name + ".json");
            var v1 = Replay<T>.Read(path);
            Assert.Equal(1, v1.Format);
            Assert.Equal(GameJson.Read<Segment<T>[]>(path), v1.Inputs);
            var a = load();
            var b = load();
            using var stream = new MemoryStream();
            var header = new ReplayMetadata("1", "1", SceneHash.FromFile(scene), a.TickRate);
            new Replay<T>(v1.Inputs, header).Write(stream);
            stream.Position = 0;
            var v2 = Replay<T>.Read(stream);
            Assert.Equal(header, v2.Metadata);
            Assert.Equal(a.StateHash(), b.StateHash());
            foreach (var (left, right) in v1.Inputs.Zip(v2.Inputs))
            {
                Assert.Equal(left.Ticks, right.Ticks);
                for (int i = 0; i < left.Ticks && !a.Finished; ++i)
                {
                    a.Step(left.Input);
                    b.Step(right.Input);
                    Assert.Equal(a.StateHash(), b.StateHash());
                }
            }
            Assert.Equal(last, b.Tick);
            Assert.True(a.Finished && b.Finished);
        }
    }

    [Theory]
    [InlineData("""{"ticks":3}""", "input")]
    [InlineData("""{"input":1}""", "ticks")]
    [InlineData("""{"ticks":0,"input":1}""", "ticks")]
    [InlineData("""{"ticks":1.2,"input":1}""", "ticks")]
    [InlineData("""{"ticks":"2","input":1}""", "ticks")]
    [InlineData("""{"ticks":2,"input":1,"typo":3}""", "typo")]
    [InlineData("""{"ticks":2,"input":false}""", "input")]
    public void SegmentErrorsShowIndexFieldAndRuleInBothFormats(string segment, string field)
    {
        var doc = JsonNode.Parse(Valid)!;
        doc["inputs"]!.AsArray().Add(JsonNode.Parse(segment));
        foreach (var (json, path) in new[] { (doc, "$.inputs[1]."), (doc["inputs"]!, "$[1].") })
        {
            using var data = new MemoryStream(Encoding.UTF8.GetBytes(json.ToJsonString()));
            string error = Assert.Throws<InvalidDataException>(() => Replay<int>.Read(data)).Message;
            Assert.Contains(path + field, error);
            Assert.DoesNotContain("System.", error);
            Assert.DoesNotContain("Engine.", error);
            Assert.Contains("segment 2", error);
        }
    }
}
