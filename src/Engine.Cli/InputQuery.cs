using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Controls;

namespace Engine.Cli;

internal static class InputQuery
{
    public static object Read<T>(InputProfile<T> profile, Dictionary<string, string> options) where T : struct
    {
        var state = profile.Load(options.GetValueOrDefault("--input"));
        var bindings = state.Bindings;
        var overlaps = bindings.Overlaps();
        if (!options.ContainsKey("--keys") && !options.ContainsKey("--stick"))
            return new { ok = true, bindings, overlaps };

        HashSet<string> held = [];
        if (options.TryGetValue("--keys", out var keys))
            foreach (string key in keys.Split(',', StringSplitOptions.TrimEntries))
            {
                if (!ControlNames.IsKey(key)) throw new ArgumentException($"--keys: Unknown key '{key}'.");
                held.Add(key);
            }
        Dictionary<string, float> sticks = [];
        if (options.TryGetValue("--stick", out var values))
            foreach (string pair in values.Split(',', StringSplitOptions.TrimEntries))
                if (pair.Split('=') is not [var name, var text] || !ControlNames.Sticks.Contains(name) ||
                    !float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ||
                    !(value is >= -1 and <= 1) || !sticks.TryAdd(name, value))
                    throw new ArgumentException($"--stick: Expected unique stick axes in [-1,1], got '{pair}'.");

        state.Update(held, sticks: sticks);
        return new
        {
            ok = true, bindings, overlaps,
            active = bindings.Buttons.Keys.Where(state.Down),
            pressed = bindings.Buttons.Keys.Where(state.Pressed),
            released = bindings.Buttons.Keys.Where(state.Released),
            axes = bindings.Axes.Keys.ToDictionary(name => name, state.Axis),
            input = profile.Resolve(state)
        };
    }

    public static JsonObject Schema()
    {
        static JsonArray Names(IEnumerable<string> names) => new(names.Select(n => (JsonNode)n).ToArray());
        static JsonObject Keys() => new()
        {
            ["type"] = "array", ["minItems"] = 1, ["items"] = new JsonObject { ["$ref"] = "#/$defs/key" }
        };
        static JsonObject Actions(JsonObject item) => new()
        {
            ["type"] = "object", ["propertyNames"] = new JsonObject { ["pattern"] = @"\S" },
            ["additionalProperties"] = item
        };
        var axis = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false,
            ["required"] = new JsonArray("negative", "positive"),
            ["properties"] = new JsonObject
            {
                ["negative"] = Keys(), ["positive"] = Keys(),
                ["stick"] = new JsonObject { ["enum"] = Names(ControlNames.Sticks) }
            }
        };
        return new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("format"),
            ["$defs"] = new JsonObject
            {
                ["key"] = new JsonObject { ["enum"] = Names(ControlNames.Keyboard.Concat(ControlNames.PadButtons)) }
            },
            ["properties"] = new JsonObject
            {
                ["format"] = new JsonObject { ["const"] = 1 },
                ["buttons"] = Actions(Keys()), ["axes"] = Actions(axis)
            }
        };
    }
}
