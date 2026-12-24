using System.Text;
using System.Text.Json.Nodes;
using Engine.Core;

namespace Pilot;

public class Memo
{
    private const string Inputs = """[{"ticks":2,"input":7}]""";
    private static string FileText(string extra) =>
        $$"""{"format":2,"engineVersion":"1","gameVersion":"2","sceneHash":"{{new string('a', 64)}}","tickRate":60{{extra}},"inputs":{{Inputs}}}""";

    private static string ConvertReplay(string text)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(text));
        using var output = new MemoryStream();
        Replay<int>.Read(input).Write(output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    [Fact]
    public void roundtrip()
    {
        foreach (string note in new[] { "", "  항구\n⚓ \"1\"  " })
        foreach (string seed in new[] { "", ",\"seed\":37" })
        {
            var document = JsonNode.Parse(FileText(seed))!.AsObject();
            document["memo"] = note;
            var output = JsonNode.Parse(ConvertReplay(document.ToJsonString()));
            Assert.True(JsonNode.DeepEquals(document, output));
        }
    }

    [Fact]
    public void schema()
    {
        var doc = Replay<int>.Schema()["oneOf"]![1]!;
        Assert.Equal("string", doc["properties"]!["memo"]?["type"]?.ToString());
        Assert.DoesNotContain(doc["required"]!.AsArray(), field => field!.ToString() == "memo");
    }

    [Fact]
    public void invalid()
    {
        foreach (string value in new[] { "null", "false", "7", "[]", "{}", "\"a\",\"memo\":\"b\"" })
            Assert.Throws<InvalidDataException>(() => ConvertReplay(FileText(",\"memo\":" + value)));
        Assert.Throws<InvalidDataException>(() => ConvertReplay(FileText(",\"comment\":1")));
    }

    [Fact]
    public void legacy()
    {
        foreach (string text in new[] { Inputs, FileText(""), FileText(",\"seed\":0") })
            Assert.Equal(text, ConvertReplay(text));
    }
}
