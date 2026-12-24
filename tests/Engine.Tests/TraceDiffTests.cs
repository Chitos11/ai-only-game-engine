using System.Text.Json.Nodes;

namespace Engine.Tests;

public sealed partial class TraceTests
{
    private JsonObject Diff(int code) => Invoke(Cli(), code, "diff", "--before", Before, "--after", After);

    private void Edit(Action<JsonObject[]> edit)
    {
        var rows = Lines(Before);
        edit(rows);
        File.WriteAllLines(After, rows.Select(row => row.ToJsonString()));
    }

    private static JsonNode OnlyChange(JsonObject result)
    {
        Assert.Equal(1, result["differenceCount"]!.GetValue<int>());
        return Assert.Single(result["differences"]!.AsArray())!;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public void FirstChangedFieldMatchesBetweenFileAndLiveModes(int changed)
    {
        Trace(Before);
        var modified = Cli((world, tick) =>
        {
            if (tick == changed) world.Find("b").Get<Stats>().Items[1] = new(42, 4);
        });
        Invoke(modified, 0, "trace", "--out", After, "--replay", Replay);
        var result = Diff(1);
        var live = Invoke(modified, 1, "diff", "--before", Before, "--replay", Replay);
        Assert.Equal(result.ToJsonString(), live.ToJsonString());
        Assert.Equal(changed, result["tick"]!.GetValue<int>());
        Assert.Equal(changed == 0 ? (int?)null : changed - 1, result["lastEqualTick"]?.GetValue<int>());
        var change = OnlyChange(result);
        Assert.Equal("b", change["entity"]!.ToString());
        Assert.Equal("demo.stats", change["component"]!.ToString());
        Assert.Equal("items[1].x", change["path"]!.ToString());
        Assert.Equal(3, change["before"]!.GetValue<int>());
        Assert.Equal(42, change["after"]!.GetValue<int>());
    }

    [Fact]
    public void ComparesCommonIdsWithoutCascadingAnInsertionOrDeletion()
    {
        Trace(Before);
        Edit(rows => rows[1]["entities"]!.AsArray().RemoveAt(0));
        var removed = OnlyChange(Diff(1));
        Assert.Equal("a", removed["entity"]!.ToString());
        Assert.Equal("after", removed["missing"]!.ToString());
        var added = OnlyChange(Invoke(Cli(), 1, "diff", "--before", After, "--after", Before));
        Assert.Equal("before", added["missing"]!.ToString());
        Edit(rows =>
        {
            var list = rows[1]["entities"]!.AsArray();
            var first = list[0];
            list.RemoveAt(0);
            list.Add(first);
        });
        Assert.Equal("order", OnlyChange(Diff(1))["kind"]!.ToString());
    }

    [Fact]
    public void CountsAllDifferencesAndLimitsDeterministicOutput()
    {
        Trace(Before);
        Edit(rows =>
        {
            var rules = rows[1]["resources"]!["demo.rules"]!.AsObject();
            for (int i = 21; i >= 0; i--) rules[$"speed{i:00}"] = i;
        });
        var result = Diff(1);
        Assert.Equal(22, result["differenceCount"]!.GetValue<int>());
        var changes = result["differences"]!.AsArray();
        Assert.Equal(20, changes.Count);
        Assert.Equal("speed00", changes[0]!["path"]!.ToString());
        Assert.Equal("speed19", changes[19]!["path"]!.ToString());
        Assert.Equal("before", changes[0]!["missing"]!.ToString());
        Assert.Equal("demo.rules", changes[0]!["resource"]!.ToString());
        Assert.Equal(result.ToJsonString(), Diff(1).ToJsonString());
    }

    [Theory]
    [InlineData("-0")]
    [InlineData("0.0")]
    [InlineData("0e0")]
    public void ComparesRawTokensEvenWhenHashesAgree(string alternate)
    {
        Trace(Before);
        string text = File.ReadAllText(Before).Replace("\"speed\":5", "\"speed\":0");
        File.WriteAllText(Before, text);
        File.WriteAllText(After, text.Replace("\"speed\":0", "\"speed\":" + alternate));
        var change = OnlyChange(Diff(1));
        Assert.Equal("0", change["before"]!.ToJsonString());
        Assert.Equal(alternate, change["after"]!.ToJsonString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExplainsAHashMismatchEvenWhenAllDisplayedValuesMatch(bool filtered)
    {
        Trace(Before, filtered ? ["--entity", "b"] : []);
        var modified = Cli((world, tick) =>
        {
            if (tick != 1) return;
            if (filtered) world.SetResource(new Rules(6));
            else { world.Spawn("temporary"); world.Remove("temporary"); }
        });
        var diff = Invoke(modified, 1, "diff", "--before", Before, "--replay", Replay);
        Assert.Equal(filtered ? "unselected" : "hashOnly", OnlyChange(diff)["kind"]!.ToString());
        Assert.Equal(1, diff["tick"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InputDifferencesAreReportedIndependentlyOfState(bool changeState)
    {
        Trace(Before);
        File.WriteAllText(Replay, """[{"ticks":4,"input":8}]""");
        var cli = Cli((world, tick) =>
        {
            if (changeState && tick == 3) world.SetResource(new Rules(6));
        });
        var result = Invoke(cli, 1, "diff", "--before", Before, "--replay", Replay);
        var input = result["input"]!;
        Assert.Equal(1, input["tick"]!.GetValue<int>());
        Assert.Equal(7, input["before"]!.GetValue<int>());
        Assert.Equal(8, input["after"]!.GetValue<int>());
        Assert.Equal(changeState ? 1 : 0, result["differenceCount"]!.GetValue<int>());
        if (changeState) Assert.Equal(3, result["tick"]!.GetValue<int>());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void DifferentEndingsPreserveTheLastCommonSample(int step)
    {
        Trace(Before, "--every", step.ToString());
        var result = Invoke(Cli(finish: 2), 1, "diff", "--before", Before, "--replay", Replay);
        Assert.Equal(step == 1 ? 2 : 0, result["lastEqualTick"]!.GetValue<int>());
        Assert.Equal(2, result["afterEnd"]!["tick"]!.GetValue<int>());
        Assert.Equal("finished", result["afterEnd"]!["reason"]!.ToString());
        Assert.Equal("range", result["beforeEnd"]!["reason"]!.ToString());
    }

    [Fact]
    public void FailureKeepsOnlyGoodFramesAndARedactedTrailerAndCanBeComparedLive()
    {
        Trace(Before);
        var failing = Cli((_, tick) =>
        {
            if (tick == 3) throw new ArgumentException("private details");
        });
        var error = Invoke(failing, 3, "trace", "--replay", Replay, "--out", After);
        Assert.True(error["traceSaved"]!.GetValue<bool>());
        Assert.Equal(3, error["tick"]!.GetValue<int>());
        Assert.DoesNotContain("private details", File.ReadAllText(After));
        var rows = Lines(After);
        Assert.Equal(5, rows.Length);
        Assert.Equal(3, rows[^1].Count);
        Assert.Equal("ArgumentException", rows[^1]["exception"]!.ToString());
        Assert.Equal("exception", rows[^1]["reason"]!.ToString());
        Assert.Equal(3, rows[^1]["tick"]!.GetValue<int>());
        var diff = Diff(1);
        Assert.Equal(2, diff["lastEqualTick"]!.GetValue<int>());
        Assert.Equal(3, diff["afterEnd"]!["tick"]!.GetValue<int>());
        Assert.Equal(diff.ToJsonString(),
            Invoke(failing, 1, "diff", "--before", Before, "--replay", Replay).ToJsonString());
    }

    [Fact]
    public void HeadersAreAdvisoryExceptForRateAndSelection()
    {
        Trace(Before);
        Edit(rows =>
        {
            rows[0]["engineVersion"] = "1.0";
            rows[0]["gameVersion"] = "2.0";
            rows[0]["seed"] = 13;
            rows[0]["sceneHash"] = new string('a', 64);
        });
        var result = Diff(0);
        Assert.Equal(5, result["comparedTicks"]!.GetValue<int>());
        var conditions = result["conditions"]!.AsObject();
        Assert.Equal(4, conditions.Count);
        Assert.Null(conditions["seed"]!["before"]);
        Assert.Equal(13, conditions["seed"]!["after"]!.GetValue<int>());
        Edit(rows => rows[0]["tickRate"] = 30);
        Diff(2);
        Edit(rows => rows[0]["selection"]!["entity"] = "b");
        Diff(2);
        Edit(rows => rows[0]["selection"]!["fields"] = new JsonArray("demo.rules"));
        Diff(2);
    }

    [Fact]
    public void ValidatesEveryLineEvenAfterFindingADifference()
    {
        Trace(Before);
        var lines = File.ReadAllLines(Before);
        foreach (var invalid in new[]
        {
            lines[..^1], [.. lines[..^1], "{"], [.. lines, lines[^1]],
            [lines[0], lines[1], lines[3], lines[2], .. lines[4..]],
            [lines[0], lines[1], .. lines[3..]], [.. lines[..^2], lines[^1]],
            [lines[0], lines[1].Replace("\"speed\":5", "\"speed\":6"), .. lines[2..^1]],
            [.. lines[..^2], "not JSON", lines[^1]], ["{}", .. lines[1..]]
        })
        {
            File.WriteAllLines(After, invalid);
            Diff(2);
        }
        Edit(rows => rows[1]["entities"]![1]!["id"] = "a");
        Diff(2);
        Edit(rows => rows[2].Remove("input"));
        Diff(2);
        Edit(rows => rows[3]["hash"] = "bad");
        Diff(2);
        Edit(rows => rows[^1]["tick"] = 1);
        Diff(2);
    }

    [Fact]
    public void InvalidEscapesAndMalformedRegistrationKeysAreFileErrorsEvenInMatchingFiles()
    {
        Trace(Before);
        string valid = File.ReadAllText(Before);
        foreach (string text in new[]
        {
            valid.Replace("\"speed\"", "\"\\ud800\""),
            valid.Replace("\"speed\":5", "\"speed\":\"\\ud800\""),
            valid.Replace("\"demo.stats\"", "\"unnamespaced\"")
        })
        {
            File.WriteAllText(After, text);
            Invoke(Cli(), 2, "diff", "--before", After, "--after", After);
        }
    }

    [Fact]
    public void FailureInStatusSavesTheLastGoodTickBetweenSamples()
    {
        var result = Invoke(Cli(failAt: 3), 3, "trace", "--replay", Replay, "--every", "4", "--out", Before);
        Assert.True(result["traceSaved"]!.GetValue<bool>());
        var rows = Lines(Before);
        Assert.Equal(new[] { 0, 2 }, rows[1..^1].Select(r => r["tick"]!.GetValue<int>()));
        Assert.Equal("exception", rows[^1]["reason"]!.ToString());
        Assert.Equal(3, rows[^1]["tick"]!.GetValue<int>());
        Invoke(Cli(failAt: 3), 0, "diff", "--before", Before, "--replay", Replay);
    }

    [Fact]
    public void SamplingReportsTheLastMatchingTickAndTheFirstObservedChange()
    {
        Trace(Before, "--every", "3", "--fields", "demo.stats.items[1].x", "--entity", "b");
        var changed = Cli((world, tick) =>
        {
            if (tick >= 1) world.Find("b").Get<Stats>().Items[1] = new(8, 4);
        });
        var result = Invoke(changed, 1, "diff", "--before", Before, "--replay", Replay);
        Assert.Equal(0, result["lastEqualTick"]!.GetValue<int>());
        Assert.Equal(3, result["tick"]!.GetValue<int>());
        Assert.Equal("items[1].x", OnlyChange(result)["path"]!.ToString());
    }

    [Fact]
    public void FileComparisonDoesNotLoadAGameAndRequiresExactlyOneOtherSource()
    {
        Trace(Before);
        string[] args = ["diff", "--before", Before];
        Invoke(Cli(), 2, args);
        Invoke(Cli(), 2, "diff", "--replay", Replay);
        Invoke(Cli(), 2, [.. args, "--after", Before, "--replay", Replay]);
        Invoke(Cli(), 2, [.. args, "--after", Before, "--scene", "other"]);
        Invoke(Cli(), 2, [.. args, "--after", Before, "--scene-mismatch", "allow"]);
        Invoke(Cli((_, _) => throw new Exception()), 0, [.. args, "--after", Before]);
    }
}
