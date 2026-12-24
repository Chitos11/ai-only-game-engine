using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;

namespace Engine.Cli;

internal sealed record Checkpoint(long Tick, JsonObject Expect);

internal sealed record Mismatch(long Tick, string Path, JsonNode? Expected, JsonNode? Actual, bool Missing = false)
{
    public bool Ok => false;
    public object IssueGuide => IssueReport.Support;
}

internal static class Checks
{
    public static Checkpoint[] Read(string path)
    {
        var checks = GameJson.Read<Checkpoint[]>(path);
        if (checks.Length == 0) throw new InvalidDataException("Expected at least one checkpoint.");
        long previous = -1;
        foreach (var check in checks)
        {
            if (check is null || check.Tick <= previous || check.Expect is not { Count: > 0 })
                throw new InvalidDataException("Use strictly increasing non-negative ticks and non-empty expect objects.");
            previous = check.Tick;
        }
        return checks;
    }

    public static Mismatch? Compare(long tick, JsonNode? expected, JsonNode? actual, string path = "state")
    {
        if (expected is JsonObject fields && actual is JsonObject values)
        {
            foreach (var (key, value) in fields)
            {
                string next = $"{path}.{key}";
                if (!values.TryGetPropertyValue(key, out var observed))
                    return new(tick, next, value, null, true);
                if (Compare(tick, value, observed, next) is { } mismatch) return mismatch;
            }
            return null;
        }
        if (expected is JsonArray array && actual is JsonArray items && array.Count == items.Count)
        {
            for (int i = 0; i < items.Count; i++)
                if (Compare(tick, array[i], items[i], $"{path}[{i}]") is { } mismatch) return mismatch;
            return null;
        }
        return JsonNode.DeepEquals(expected, actual) ? null : new(tick, path, expected, actual);
    }
}
