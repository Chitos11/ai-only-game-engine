using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed record SoundCondition(string? Name = null, long? Count = null);

internal sealed record Checkpoint(long Tick, JsonObject? Expect = null, FrameCondition[]? Frame = null,
    SoundCondition[]? Sound = null, string? Scene = null)
{
    // Undefined when omitted. An explicit null asserts silence.
    public JsonElement Music { get; init; }
}

internal sealed record Mismatch(long Tick, string Path, JsonNode? Expected, JsonNode? Actual, bool Missing = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? LastTick = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Language { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Key { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<Mismatch>? Failures { get; init; }
    public bool Ok => false;
    public object IssueGuide => IssueReport.Support;
}

internal static class Checks
{
    public static Checkpoint[] Read(string path, IReadOnlyList<string>? sounds)
    {
        var input = GameJson.Read<JsonElement>(path);
        try { return Parse(input, "$", sounds); }
        catch (JsonException ex) { throw new InvalidDataException($"{ex.Path}: {ex.Message}", ex); }
    }

    public static Checkpoint[] Parse(JsonElement input, string path, IReadOnlyList<string>? sounds)
    {
        JsonException Invalid(string suffix, string message) => new(message, path + suffix, null, null);
        Checkpoint[] checks;
        try { checks = GameJson.FromElement<Checkpoint[]>(input) ?? throw new JsonException("Expected checkpoints."); }
        catch (JsonException ex) { throw Invalid(ex.Path?.TrimStart('$') ?? "", ex.Message); }

        if (checks.Length == 0) throw Invalid("", "Expected at least one checkpoint.");
        const string rule = "Use strictly increasing non-negative ticks and non-empty expect objects or frame checks.";
        long previous = -1;
        for (int i = 0; i < checks.Length; i++)
        {
            var check = checks[i];
            if (check is null) throw Invalid($"[{i}]", rule);
            if (check.Tick <= previous) throw Invalid($"[{i}].tick", rule);
            var item = input[i];
            if (item.TryGetProperty("expect", out _) && check.Expect is not { Count: > 0 })
                throw Invalid($"[{i}].expect", rule);
            if (item.TryGetProperty("frame", out var conditions))
            {
                if (check.Frame is not { Length: > 0 }) throw Invalid($"[{i}].frame", rule);
                for (int j = 0; j < check.Frame.Length; j++)
                {
                    string field = $"[{i}].frame[{j}]";
                    var condition = check.Frame[j];
                    if (condition == null) throw Invalid(field, "Expected a frame condition.");
                    // Optional fields may be omitted, but explicit null must not silently disable a check.
                    foreach (var option in conditions[j].EnumerateObject())
                        if (option.Value.ValueKind == JsonValueKind.Null)
                            throw Invalid(field + "." + option.Name, "A frame condition cannot contain null.");
                    if (condition.InvalidReason() is { } reason) throw Invalid(field, reason);
                }
            }
            if (item.TryGetProperty("sound", out _))
            {
                if (sounds == null) throw Invalid($"[{i}].sound", "This game has no registered sounds.");
                if (check.Sound is not { Length: > 0 }) throw Invalid($"[{i}].sound", "Expected sound checks.");
                for (int j = 0; j < check.Sound.Length; j++)
                {
                    string field = $"[{i}].sound[{j}]";
                    var condition = check.Sound[j];
                    if (condition == null) throw Invalid(field, "Expected a sound condition.");
                    if (condition.Name == null || !sounds.Contains(condition.Name))
                        throw Invalid(field + ".name", "Expected a registered sound name.");
                    if (condition.Count is null or < 0)
                        throw Invalid(field + ".count", "Expected a non-negative sound count.");
                }
            }
            if (item.TryGetProperty("scene", out _) && string.IsNullOrWhiteSpace(check.Scene))
                throw Invalid($"[{i}].scene", "Expected a non-empty scene name.");
            if (check.Music.ValueKind != JsonValueKind.Undefined)
            {
                if (sounds == null) throw Invalid($"[{i}].music", "This game has no registered sounds.");
                if (check.Music.ValueKind != JsonValueKind.Null && (check.Music.ValueKind != JsonValueKind.String ||
                    string.IsNullOrWhiteSpace(check.Music.GetString())))
                    throw Invalid($"[{i}].music", "Expected a music name or null for silence.");
            }
            else if (check is { Expect: null, Frame: null, Sound: null, Scene: null }) throw Invalid($"[{i}]", rule);
            previous = check.Tick;
        }
        return checks;
    }

    public static JsonObject Schema(IReadOnlyList<string>? sounds)
    {
        static JsonArray Alternatives(params string[] keys) =>
            new(keys.Select(key => new JsonObject { ["required"] = new JsonArray(key) }).ToArray());
        var box = GameJson.Schema(typeof(FrameBox));
        foreach (string size in new[] { "width", "height" }) box["properties"]![size]!["minimum"] = 0;

        var condition = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["allOf"] = new JsonArray(
                new JsonObject { ["anyOf"] = Alternatives("entity", "name") },
                new JsonObject { ["anyOf"] = Alternatives("visible", "text", "inside", "topAt", "textFits") },
                new JsonObject { ["if"] = new JsonObject { ["required"] = new JsonArray("textFits") },
                    ["then"] = new JsonObject { ["required"] = new JsonArray("name"),
                        ["not"] = new JsonObject { ["required"] = new JsonArray("entity") } } }),
            ["properties"] = new JsonObject
            {
                ["entity"] = new JsonObject { ["type"] = "string", ["pattern"] = @"\S" },
                ["name"] = new JsonObject { ["type"] = "string", ["pattern"] = @"\S" },
                ["textFits"] = new JsonObject { ["type"] = "boolean" },
                ["visible"] = new JsonObject { ["type"] = "boolean" },
                ["text"] = new JsonObject { ["type"] = "string" },
                ["inside"] = box, ["topAt"] = GameJson.Schema(typeof(FramePoint))
            }
        };
        var checks = GameJson.Schema(typeof(Checkpoint[])).AsObject();
        checks["minItems"] = 1;
        checks["description"] = "Strictly increasing checkpoint ticks.";
        var item = checks["items"]!;
        item["anyOf"] = sounds == null ? Alternatives("expect", "frame", "scene") : Alternatives("expect", "frame", "sound", "scene", "music");
        var fields = item["properties"]!;
        fields["tick"]!["minimum"] = 0;
        fields["tick"]!["maximum"] = long.MaxValue;
        fields["scene"] = new JsonObject { ["type"] = "string", ["pattern"] = @"\S" };
        if (sounds == null) fields.AsObject().Remove("music");
        else fields["music"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["pattern"] = @"\S" };
        fields["expect"] = new JsonObject { ["type"] = "object", ["minProperties"] = 1 };
        fields["frame"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["items"] = condition };
        if (sounds == null) fields.AsObject().Remove("sound");
        else fields["sound"] = new JsonObject
        {
            ["type"] = "array", ["minItems"] = 1,
            ["description"] = "Cumulative through this tick. " + SoundFiles.Description,
            ["items"] = new JsonObject
            {
                ["type"] = "object", ["additionalProperties"] = false,
                ["required"] = new JsonArray("name", "count"),
                ["properties"] = new JsonObject
                {
                    ["name"] = new JsonObject { ["enum"] = new JsonArray(sounds.Select(n => (JsonNode)n).ToArray()) },
                    ["count"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = long.MaxValue }
                }
            }
        };
        return checks;
    }

    // A checkpoint and observation at the same tick must see one snapshot of the game.
    public static object Verify<T>(Simulation<T> game, Action<long> advance, Func<JsonElement> inspect,
        Checkpoint[] checks, long[] observe, JsonArray? observations, Func<Frame2D>? draw, SoundLog? sounds,
        Func<UiLayout>? ui = null) where T : struct
    {
        if (draw == null && checks.Any(check => check.Frame != null))
            throw new ArgumentException("Frame checks require a game with DrawFrame.");
        int i = 0, j = 0;
        while (i < checks.Length || j < observe.Length)
        {
            long tick = Math.Min(i < checks.Length ? checks[i].Tick : long.MaxValue,
                j < observe.Length ? observe[j] : long.MaxValue);
            advance(tick);
            if (game.Tick != tick) return new Mismatch(game.Tick, "tick", tick, game.Tick);
            var check = i < checks.Length && checks[i].Tick == tick ? checks[i] : null;
            bool observing = j < observe.Length && observe[j] == tick;
            var state = observing || check?.Expect != null ? JsonNode.Parse(inspect().GetRawText()) : null;
            if (observing)
            {
                observations!.Add(new JsonObject { ["tick"] = tick, ["state"] = state });
                j++;
            }
            if (check == null) continue;
            if (check.Scene != null && check.Scene != game.Scene)
                return new Mismatch(tick, "scene", check.Scene, game.Scene);
            if (check.Expect != null && Compare(tick, check.Expect, state) is { } mismatch) return mismatch;
            if (check.Frame is { } conditions)
            {
                // Advance once per tick. Redraw that snapshot for each requested language.
                var layout = ui?.Invoke();
                var languages = layout?.AllLanguages == true ? layout.Translations!.Codes : null;
                List<Mismatch>? failures = null;
                for (int n = 0; n < (languages?.Length ?? 1); n++)
                {
                    if (languages != null) layout!.ChangeLanguage(languages[n]);
                    var frame = draw!();
                    for (int k = 0; k < conditions.Length; k++)
                    {
                        if (conditions[k].Compare(frame, tick, k, layout) is not { } failure) continue;
                        if (layout?.Language == null) return failure;
                        string? name = conditions[k].Name;
                        var item = layout.Elements.FirstOrDefault(e => e.Name == name);
                        failure = failure with { Language = layout.Language, Key = item?.TextKey, Name = name };
                        if (languages == null) return failure;
                        (failures ??= []).Add(failure);
                    }
                }
                if (failures != null) return failures[0] with { Failures = failures };
            }
            if (check.Music.ValueKind != JsonValueKind.Undefined && check.Music.GetString() != sounds!.Music)
                return new Mismatch(tick, "music", check.Music.GetString(), sounds.Music);
            if (check.Sound is { } requests)
                for (int k = 0; k < requests.Length; k++)
                {
                    string name = requests[k].Name!;
                    long actual = sounds!.Count(name);
                    if (requests[k].Count != actual)
                        return new Mismatch(tick, $"sound[{k}].count", requests[k].Count, actual,
                            LastTick: sounds.LastTick(name));
                }
            i++;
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
