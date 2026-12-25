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
    public static Checkpoint[] Read(string path) => Validate(GameJson.Read<Checkpoint[]>(path));

    public static Checkpoint[] Validate(Checkpoint[] checks, string? path = null)
    {
        Exception Invalid(string suffix, string message) => path == null
            ? new InvalidDataException(message) : new JsonException(message, path + suffix, null, null);

        if (checks.Length == 0) throw Invalid("", "Expected at least one checkpoint.");
        const string rule = "Use strictly increasing non-negative ticks and non-empty expect objects.";
        long previous = -1;
        for (int i = 0; i < checks.Length; i++)
        {
            var check = checks[i];
            if (check is null) throw Invalid($"[{i}]", rule);
            if (check.Tick <= previous) throw Invalid($"[{i}].tick", rule);
            if (check.Expect is not { Count: > 0 }) throw Invalid($"[{i}].expect", rule);
            previous = check.Tick;
        }
        return checks;
    }

    // A checkpoint and observation at the same tick must see one snapshot of the game.
    public static object Verify<T>(Simulation<T> game, Action<long> advance, Func<JsonElement> inspect,
        Checkpoint[] checks, long[] observe, JsonArray? observations) where T : struct
    {
        int i = 0, j = 0;
        while (i < checks.Length || j < observe.Length)
        {
            long tick = Math.Min(i < checks.Length ? checks[i].Tick : long.MaxValue,
                j < observe.Length ? observe[j] : long.MaxValue);
            advance(tick);
            if (game.Tick != tick) return new Mismatch(game.Tick, "tick", tick, game.Tick);
            var state = JsonNode.Parse(inspect().GetRawText());
            if (j < observe.Length && observe[j] == tick)
            {
                observations!.Add(new JsonObject { ["tick"] = tick, ["state"] = state });
                j++;
            }
            if (i < checks.Length && checks[i].Tick == tick)
            {
                if (Compare(tick, checks[i].Expect, state) is { } mismatch) return mismatch;
                i++;
            }
        }
        return new { ok = true, game.Tick, checks = checks.Length, game.Finished };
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
