using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Controls;

/// <summary>Portable names, independent of key codes and controller driver enums.</summary>
public static class ControlNames
{
    public static IReadOnlyList<string> Keyboard { get; } = [
        .. "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789".Select(c => c.ToString()),
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "Left", "Right", "Up", "Down", "Space", "Enter", "Escape", "Tab", "Backspace", "Shift", "Control", "Alt"
    ];
    public static IReadOnlyList<string> PadButtons { get; } = [
        "Pad.Up", "Pad.Down", "Pad.Left", "Pad.Right", "Pad.Start", "Pad.Back",
        "Pad.LeftStick", "Pad.RightStick", "Pad.LeftShoulder", "Pad.RightShoulder",
        "Pad.A", "Pad.B", "Pad.X", "Pad.Y"
    ];
    public static IReadOnlyList<string> Sticks { get; } = ["Pad.LeftX", "Pad.LeftY", "Pad.RightX", "Pad.RightY"];
    public static bool IsKey(string name) => Keyboard.Contains(name) || PadButtons.Contains(name);
}

public sealed record AxisBinding(string[] Negative, string[] Positive,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Stick = null);

/// <summary>Format 1. A physical control may be shared by several different actions.</summary>
public sealed class InputBindings
{
    public int Format => 1;
    public IReadOnlyDictionary<string, string[]> Buttons { get; }
    public IReadOnlyDictionary<string, AxisBinding> Axes { get; }

    private InputBindings(Dictionary<string, string[]> buttons, Dictionary<string, AxisBinding> axes)
        => (Buttons, Axes) = (buttons, axes);

    public static InputBindings Read(string file)
    {
        using var stream = File.OpenRead(file);
        using var doc = JsonDocument.Parse(stream);
        var root = Fields(doc.RootElement, "$", "format", "buttons", "axes");
        if (root.GetValueOrDefault("format") is not { ValueKind: JsonValueKind.Number } version ||
            !version.TryGetInt32(out int format) || format != 1)
            throw new InvalidDataException("$.format: Expected 1.");

        Dictionary<string, string[]> buttons = [];
        if (root.TryGetValue("buttons", out var buttonMap))
            foreach (var (name, keys) in Fields(buttonMap, "$.buttons"))
                buttons.Add(name, Keys(keys, "$.buttons." + name));

        Dictionary<string, AxisBinding> axes = [];
        if (root.TryGetValue("axes", out var axisMap))
            foreach (var (name, axis) in Fields(axisMap, "$.axes"))
            {
                string path = "$.axes." + name;
                if (buttons.ContainsKey(name)) throw new InvalidDataException($"{path}: Already a button.");
                var fields = Fields(axis, path, "negative", "positive", "stick");
                var negative = Keys(fields.GetValueOrDefault("negative"), path + ".negative");
                var positive = Keys(fields.GetValueOrDefault("positive"), path + ".positive");
                for (int i = 0; i < positive.Length; i++)
                    if (negative.Contains(positive[i]))
                        throw new InvalidDataException($"{path}.positive[{i}]: '{positive[i]}' is also negative.");
                string? stick = null;
                if (fields.TryGetValue("stick", out var source))
                {
                    if (source.ValueKind != JsonValueKind.String || !ControlNames.Sticks.Contains(source.GetString()!))
                        throw new InvalidDataException($"{path}.stick: Unknown stick axis '{source}'.");
                    stick = source.GetString();
                }
                axes.Add(name, new(negative, positive, stick));
            }
        return new(buttons, axes);
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement value, string path, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException($"{path}: Expected an object.");
        Dictionary<string, JsonElement> fields = [];
        foreach (var field in value.EnumerateObject())
        {
            if (string.IsNullOrWhiteSpace(field.Name) || allowed.Length > 0 && !allowed.Contains(field.Name))
                throw new InvalidDataException($"{path}.{field.Name}: Unknown field or empty name.");
            if (!fields.TryAdd(field.Name, field.Value))
                throw new InvalidDataException($"{path}.{field.Name}: Duplicate field.");
        }
        return fields;
    }

    private static string[] Keys(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
            throw new InvalidDataException($"{path}: Supply at least one key or pad button.");
        string[] keys = new string[value.GetArrayLength()];
        for (int i = 0; i < keys.Length; i++)
        {
            var key = value[i];
            if (key.ValueKind != JsonValueKind.String || !ControlNames.IsKey(key.GetString()!))
                throw new InvalidDataException($"{path}[{i}]: Unknown key or pad button '{key}'.");
            keys[i] = key.GetString()!;
        }
        return keys;
    }

    public Dictionary<string, string[]> Overlaps()
    {
        var sources = Buttons.SelectMany(pair => pair.Value.Select(key => (key, name: pair.Key)))
            .Concat(Axes.SelectMany(pair => pair.Value.Negative.Concat(pair.Value.Positive)
                .Append(pair.Value.Stick).OfType<string>().Select(key => (key, name: pair.Key))));
        return sources.Distinct().GroupBy(item => item.key, item => item.name)
            .Where(group => group.Count() > 1).ToDictionary(group => group.Key, group => group.ToArray());
    }
}
