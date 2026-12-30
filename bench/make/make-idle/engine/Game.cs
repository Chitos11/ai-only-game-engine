using System.Text.Json;
using static SDL3.SDL;

class Game
{
    static long Read(JsonElement s, string name) => s.TryGetProperty(name, out var n) ? n.GetInt64() : 0;
    bool live;
    const string FileName = "station.save";
    string? saved;
    bool paid, warning;
    long reward;

    public void Start(JsonElement s)
    {
        Restore(s);
        warning = s.TryGetProperty("warning", out var w) && w.GetBoolean();
    }

    public object Step(JsonElement input)
    {
        reward = 0;
        string? action = input.TryGetProperty("op", out var op) ? op.GetString() : "";
        switch (action)
        {
            case "save":
                saved = Snapshot();
                warning = paid = false;
                break;
            case "corrupt": saved = "?"; break;
            case "reset":
                Restore(JsonSerializer.SerializeToElement(new { }));
                warning = false;
                break;
            case "load" when saved != null:
                try
                {
                    using var data = JsonDocument.Parse(saved);
                    Restore(data.RootElement);
                    reward = paid ? 0 : Math.Clamp(Read(input, "away"), 0, 28800) * Rate();
                    Gain(reward);
                    paid = true;
                    saved = Snapshot();
                }
                catch (JsonException) { warning = true; }
                break;
            default: Update(action, input); break;
        }
        if (live && (action == "save" || action == "corrupt" || action == "load" && !warning) && saved != null)
            File.WriteAllText(FileName, saved);
        return State();
    }

    // MODEL

    HashSet<Keycode> previous = [];
    public object Controls(HashSet<Keycode> keys, long tick)
    {
        live = true;
        if (tick == 1 && File.Exists(FileName)) saved = File.ReadAllText(FileName);
        var key = keys.Except(previous).FirstOrDefault();
        previous = [..keys];
        for (int i = 0; i < 4; i++)
            if (key == Keycode.Alpha1 + (uint)i)
                return new { op = "buy", index = i, count = keys.Contains(Keycode.LShift) ? 10 :
                    keys.Contains(Keycode.LCtrl) ? -1 : 1 };
        if (key == Keycode.L && File.Exists(FileName))
            return new { op = "load", away = (long)(System.DateTime.UtcNow - File.GetLastWriteTimeUtc(FileName)).TotalSeconds };
        return new { op = key switch { Keycode.Space => "tap", Keycode.C => "coat", Keycode.S => "save",
            Keycode.R => "reset", Keycode.D => "depart", _ => tick % 30 == 0 ? "wait" : "" }, seconds = 1 };
    }

    public void Draw(nint canvas, JsonElement s)
    {
        SetRenderDrawColor(canvas, 155, 230, 240, 255);
        RenderDebugText(canvas, 45, 40, "Dewpost    Space gather    1-4 buy    Shift x10    Ctrl max");
        RenderDebugText(canvas, 45, 70, "C coat    D depart    S save    L load    R reset");
        RenderDebugText(canvas, 45, 120, $"Dew {s.GetProperty("coins")}   +{Rate()}/s   Stamps {s.GetProperty("stamps")}");
        for (int i = 0; i < 4; i++)
            RenderDebugText(canvas, 45, 170 + 50 * i,
                $"{i + 1}  Station   Lv {s.GetProperty("levels")[i]}   Cost {s.GetProperty("prices")[i]}");
        if (warning) RenderDebugText(canvas, 45, 400, "Damaged save");
    }
}
