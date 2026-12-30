using System.Text.Json;
using Engine.Rendering;
using System.Drawing;
using Starter;

class Game
{
    static long Read(JsonElement s, string name) => s.TryGetProperty(name, out var n) ? n.GetInt64() : 0;
    string path = "";
    bool paid, warning;
    long reward;

    public void Start(JsonElement s)
    {
        path = s.GetProperty("savepath").GetString()!;
        Restore(s);
        warning = s.TryGetProperty("warning", out var w) && w.GetBoolean();
    }

    void Save() => File.WriteAllText(path, JsonSerializer.Serialize(new { paid, data = Snapshot() }));

    public object Step(JsonElement input)
    {
        reward = 0;
        string? action = input.TryGetProperty("op", out var op) ? op.GetString() : "";
        switch (action)
        {
            case "save":
                warning = paid = false;
                Save();
                break;
            case "corrupt": File.WriteAllText(path, "?"); break;
            case "reset":
                Restore(JsonSerializer.SerializeToElement(new { }));
                warning = false;
                break;
            case "load" when File.Exists(path):
                try
                {
                    using var file = JsonDocument.Parse(File.ReadAllText(path));
                    using var data = JsonDocument.Parse(file.RootElement.GetProperty("data").GetString()!);
                    Restore(data.RootElement);
                    paid = file.RootElement.GetProperty("paid").GetBoolean();
                    reward = paid ? 0 : Math.Clamp(Read(input, "away"), 0, 28800) * Rate();
                    Gain(reward);
                    paid = true;
                    Save();
                }
                catch (JsonException) { warning = true; }
                break;
            default: Update(action, input); break;
        }
        return State();
    }

    // MODEL

    Input last;
    public object Controls(Input keys, long tick)
    {
        var prev = last;
        last = keys;
        int i = keys.One && !prev.One ? 0 : keys.Two && !prev.Two ? 1 :
                keys.Three && !prev.Three ? 2 : keys.Four && !prev.Four ? 3 : -1;
        if (i >= 0) return new { op = "buy", index = i, count = keys.Shift ? 10 : keys.Control ? -1 : 1 };
        if (keys.L && !prev.L && File.Exists(path))
            return new { op = "load", away = (long)(DateTime.UtcNow - File.GetLastWriteTimeUtc(path)).TotalSeconds };
        return new { op = keys.Space && !prev.Space ? "tap" : keys.C && !prev.C ? "coat" :
            keys.S && !prev.S ? "save" : keys.D && !prev.D ? "depart" : tick % 30 == 0 ? "wait" : "", seconds = 1 };
    }

    public void Draw(Frame2D frame, JsonElement state)
    {
        void Label(int y, string text) => frame.Text(text, new(0, y, 960, 32), "Segoe UI", 20, Color.LightCyan);
        Label(40, "Dewpost    Space gather    1-4 buy    Shift x10    Ctrl max");
        Label(76, "C coat    D depart    S save    L load    R reset");
        var s = JsonSerializer.SerializeToElement(State());
        Label(130, $"Dew {s.GetProperty("coins")}   +{Rate()}/s   Stamps {s.GetProperty("stamps")}");
        for (int i = 0; i < 4; i++)
            Label(180 + 50 * i, $"{i + 1}  Station   Lv {s.GetProperty("levels")[i]}   Cost {s.GetProperty("prices")[i]}");
        if (warning) Label(400, "Damaged save");
    }
}
