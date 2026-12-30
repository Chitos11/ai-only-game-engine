using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Controls;
using Engine.Core;

namespace Engine.Cli;

// A drive file models window events. It never constructs a game-specific input.
internal sealed record DrivePointer(float X, float Y, string? Button = null, float Wheel = 0);
internal sealed record DriveResize(int Width, int Height);
internal sealed record DriveStep(int Ticks, string[]? Down = null, string[]? Up = null,
    Dictionary<string, float>? Sticks = null, DrivePointer? Pointer = null, string? Text = null,
    bool? Focus = null, bool? Minimized = null, DriveResize? Resize = null,
    long? Tick = null, JsonObject? Expect = null);

internal sealed record WindowDrive(int Format, DriveStep[] Steps)
{
    const int MaxTicks = 100000, MaxSteps = 10000, MaxSize = 4096;

    public static WindowDrive Read(string file)
    {
        var root = GameJson.Read<JsonElement>(file);
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var format)
            || format.ValueKind != JsonValueKind.Number || !format.TryGetInt32(out int version) || version != 1)
            throw new InvalidDataException("Expected drive format 1.");
        if (!root.TryGetProperty("steps", out var steps) || steps.ValueKind != JsonValueKind.Array ||
            steps.GetArrayLength() is < 1 or > MaxSteps)
            throw new InvalidDataException($"Expected 1 to {MaxSteps} drive steps.");
        foreach (var property in root.EnumerateObject())
            if (property.Name is not ("format" or "steps"))
                throw new InvalidDataException($"Unknown drive field '{property.Name}'.");

        var result = new DriveStep[steps.GetArrayLength()];
        int total = 0, index = 0;
        foreach (var raw in steps.EnumerateArray())
        {
            InvalidDataException Bad(string field, string reason) =>
                new($"Drive step {index + 1} at $.steps[{index}]{field}: {reason}");
            if (raw.ValueKind != JsonValueKind.Object) throw Bad("", "Expected an object.");
            foreach (var item in raw.EnumerateObject())
                if (item.Value.ValueKind == JsonValueKind.Null)
                    throw Bad("." + item.Name, "Omit unused fields.");
            if (!raw.TryGetProperty("ticks", out _)) throw Bad(".ticks", "Expected a non-negative integer.");
            void CheckObject(string name, params string[] required)
            {
                if (!raw.TryGetProperty(name, out var obj) || obj.ValueKind != JsonValueKind.Object) return;
                foreach (var field in required)
                    if (!obj.TryGetProperty(field, out _)) throw Bad($".{name}.{field}", "Required field.");
                foreach (var property in obj.EnumerateObject())
                    if (property.Value.ValueKind == JsonValueKind.Null)
                        throw Bad($".{name}.{property.Name}", "Omit unused fields.");
            }
            CheckObject("pointer", "x", "y");
            CheckObject("resize", "width", "height");
            DriveStep step;
            try { step = GameJson.FromElement<DriveStep>(raw)!; }
            catch (JsonException ex) { throw Bad(ex.Path?.TrimStart('$') ?? "", "Invalid or unknown field. See describe drive."); }
            if (step.Ticks < 0 || step.Ticks > MaxTicks - total)
                throw Bad(".ticks", $"Expected non-negative ticks, at most {MaxTicks} in total.");
            total += step.Ticks;
            void Keys(string field, string[]? names)
            {
                if (names == null) return;
                foreach (var key in names)
                    if (!ControlNames.IsKey(key)) throw Bad(field, $"Unknown key '{key}'. See input --keys.");
            }
            Keys(".down", step.Down);
            Keys(".up", step.Up);
            if (step.Sticks != null)
                foreach (var (name, value) in step.Sticks)
                    if (!ControlNames.Sticks.Contains(name) || value is not (>= -1 and <= 1))
                        throw Bad(".sticks." + name, "Expected an axis from input --keys and a value from -1 to 1.");
            if (step.Resize is { } size)
            {
                if (size.Width is < 1 or > MaxSize) throw Bad(".resize.width", $"Expected 1 to {MaxSize}.");
                if (size.Height is < 1 or > MaxSize) throw Bad(".resize.height", $"Expected 1 to {MaxSize}.");
            }
            if (step.Pointer is { } mouse)
            {
                if (!float.IsFinite(mouse.X) || !float.IsFinite(mouse.Y) || !float.IsFinite(mouse.Wheel))
                    throw Bad(".pointer", "Use finite coordinates and wheel motion.");
                if (mouse.Button is not (null or "down" or "up"))
                    throw Bad(".pointer.button", "Expected down or up.");
            }
            if (step.Text?.Contains('\0') == true) throw Bad(".text", "Text cannot contain NUL.");
            if (step.Tick < 0) throw Bad(".tick", "Expected a non-negative game tick.");
            if (step.Expect is { Count: 0 }) throw Bad(".expect", "Expected at least one state field.");
            result[index++] = step;
        }
        return new(1, result);
    }

    public static JsonObject Schema()
    {
        JsonObject Type(string type) => new() { ["type"] = type };
        JsonObject Range(int min, int max) => new() { ["type"] = "integer", ["minimum"] = min, ["maximum"] = max };
        JsonObject Fields(JsonObject fields, params string[] required) => new()
        {
            ["type"] = "object", ["properties"] = fields, ["additionalProperties"] = false,
            ["required"] = JsonSerializer.SerializeToNode(required)
        };
        var keys = new JsonObject
        {
            ["type"] = "array",
            ["items"] = new JsonObject { ["enum"] = JsonSerializer.SerializeToNode(ControlNames.Keyboard.Concat(ControlNames.PadButtons)) }
        };
        var axes = new JsonObject();
        foreach (var axis in ControlNames.Sticks)
            axes[axis] = new JsonObject { ["type"] = "number", ["minimum"] = -1, ["maximum"] = 1 };
        var step = Fields(new()
        {
            ["ticks"] = Range(0, MaxTicks), ["down"] = keys, ["up"] = keys.DeepClone(), ["sticks"] = Fields(axes),
            ["pointer"] = Fields(new()
            {
                ["x"] = Type("number"), ["y"] = Type("number"), ["wheel"] = Type("number"),
                ["button"] = new JsonObject { ["enum"] = new JsonArray("down", "up") }
            }, "x", "y"),
            ["text"] = Type("string"), ["focus"] = Type("boolean"), ["minimized"] = Type("boolean"),
            ["resize"] = Fields(new() { ["width"] = Range(1, MaxSize), ["height"] = Range(1, MaxSize) }, "width", "height"),
            ["tick"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0 },
            ["expect"] = new JsonObject { ["type"] = "object", ["minProperties"] = 1 }
        }, "ticks");
        var schema = Fields(new()
        {
            ["format"] = new JsonObject { ["const"] = 1 },
            ["steps"] = new JsonObject { ["type"] = "array", ["minItems"] = 1, ["maxItems"] = MaxSteps, ["items"] = step }
        }, "format", "steps");
        schema["description"] = $"play --drive FILE. Up to {MaxTicks} ticks total. Apply window changes, up, down, sticks, logical pointer and text before ticks. Check tick and expect against the resulting state. Inactive steps consume no game ticks. Their combined ticks at the game's tick rate give the Inactive duration to PlaySession.Resumed before the next Step.";
        return schema;
    }

    public void Check(int index, long tick, Func<JsonElement> inspect)
    {
        var step = Steps[index];
        if (step.Tick is { } expected && tick != expected)
            throw new InvalidDataException($"Drive step {index + 1} tick: expected {expected}, actual {tick}.");
        if (step.Expect == null) return;
        var mismatch = Checks.Compare(tick, step.Expect, JsonNode.Parse(inspect().GetRawText()));
        if (mismatch != null)
        {
            string actual = mismatch.Missing ? "missing" : mismatch.Actual?.ToJsonString() ?? "null";
            throw new InvalidDataException($"Drive step {index + 1} {mismatch.Path}: expected {mismatch.Expected?.ToJsonString() ?? "null"}, actual {actual}.");
        }
    }
}

internal interface IDrivenWindow<TGame>
{
    void Drive(WindowDrive script, Func<TGame, JsonElement> inspect);
}
