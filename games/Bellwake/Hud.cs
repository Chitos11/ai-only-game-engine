using System.Drawing;
using Engine.Cli;
using Engine.Rendering;
using Starter;

internal sealed class Hud
{
    UiLayout? screen;
    string? initialLanguage;
    public PlayerOptions? PendingRestart { get; set; }
    static readonly Color Cream = Color.FromArgb(255, 245, 212);
    static readonly Color Blue = Color.FromArgb(91, 245, 220);
    static readonly Color Gold = Color.FromArgb(255, 196, 83);

    public void Bind(Demo g, UiLayout ui)
    {
        if (screen != ui)
        {
            screen = ui;
            initialLanguage = ui.Language;
        }
        // Reconstruct from the starting locale and the snapshot, even when
        // rendering a replay directly at the tick of a language change.
        bool alternate = (PendingRestart?.Language ?? g.Run.Language) == 1;
        string language = ((initialLanguage == "en") ^ alternate) ? "en" : "ko";
        if (ui.Language != language) ui.ChangeLanguage(language);
        string T(string key) => ui.Translate(key);
        var run = g.Run;
        var b = g.State;
        bool title = g.Room.Number == 0;
        bool menu = b.Paused || b.Choosing;
        bool play = !menu && !title && !g.Finished;
        void Text(string name, string value, bool show) => ui.Set(name, value, visible: show);
        foreach (string key in new[] { "subtitle", "begin", "titleHint" }) Text(key, T(key), title && !menu);
        Text("life", $"{T("health")}    {run.Hp} / {run.Max}", play);
        Text("room", play ? T("room" + g.Room.Number) : "", play);
        List<string> relics = [];
        for (int i = 0; i < run.Relics.Length; i++)
            if (run.Relics[i] > 0) relics.Add(T("item" + i) + (run.Relics[i] > 1 ? " ×" + run.Relics[i] : ""));
        Text("relics", relics.Count == 0 ? T("empty") : string.Join("  ·  ", relics), play);
        Text("count", b.Open ? T("gate") :
            T("remaining") + "  " + g.Foes.Count(f => f.Unit.Hp > 0)
                + (g.Room.Number == 4 ? "" : b.TideAt == 0 ? "    I / II" : "    II / II"), play);
        Text("hint", T(b.Open && g.Room.Number < 4 ? "exit" :
            b.TideAt != 0 && g.Now - b.TideAt < 36 ? "echo" : "fight"), play && g.Room.Number != 4);
        string cooldown = g.Active(b.Breath) ? $"{b.Breath.Remaining(g.Now)}" : T("ready");
        Text("charge", T("charged") + "   " + cooldown, play);
        Text("boss", T(g.Foes.Any(f => f.Unit.Enraged) ? "boss2" : "boss1"), play && g.Room.Number == 4 && !b.Open);
        Text("menu", T(b.Choosing ? "choose" : "paused"), menu);
        Text("nav", T("nav"), menu);
        int volume = PendingRestart?.Volume ?? run.Volume;
        string[] options = [T("resume"), T("again"), T("volume") + $"    {volume * 25}%", T("lang")];
        for (int i = 0; i < options.Length; i++)
        {
            string value = options[i];
            if (b.Choosing && i < 3)
            {
                int k = b.Choice[i];
                var r = g.Rules;
                string bonus = k switch
                {
                    0 => "+" + r.Edge, 1 => "+" + r.Wave, 2 => "-" + r.Tempo,
                    3 => "+" + r.Shell, 4 => "+" + r.Tide, _ => "+" + r.Spark
                };
                value = T("item" + k) + "     /     " + T("bonus" + k) + "  " + bonus;
            }
            Text("option" + i, (i == b.Cursor ? ">   " : "") + value, menu && (!b.Choosing || i < 3));
        }
        Text("finish", T(run.Won ? "victory" : "loss"), g.Finished);
        Text("score", T("score") + "    " + run.Defeated, g.Finished);
        Text("retry", T("retry"), g.Finished);
    }

    public static bool Paint(Frame2D frame, UiElement item)
    {
        if (item.Name == "root") return true;
        bool button = item.Name.StartsWith("option", StringComparison.Ordinal);
        bool selected = item.Text.StartsWith('>') || item.Name == "begin";
        if (button || selected)
            frame.Rectangle(item.Bounds, selected ? Gold : Color.FromArgb(27, 60, 78));
        var tint = selected ? Color.FromArgb(8, 20, 35) : item.Name switch
        {
            "finish" or "room" or "boss" or "menu" => Gold,
            "count" or "relics" or "charge" or "nav" or "score" => Blue,
            _ => Cream
        };
        int size = item.Name switch
        {
            "finish" => 31, "menu" => 29, "room" => 24, "subtitle" => 22, "begin" => 23,
            "hint" => 15, "nav" or "charge" => 16, "titleHint" or "relics" or "count" => 17,
            "retry" or "score" => 19, _ => button ? 20 : 18
        };
        frame.Text(item.Text, item.Bounds, "Segoe UI", size, tint, bold: selected || size >= 22);
        return true;
    }
}
