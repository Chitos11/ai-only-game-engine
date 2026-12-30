using System.Drawing;
using System.Text.Json;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;

namespace Dewpost;

internal static class Program
{
    static readonly Size Canvas = new(720, 900);
    internal static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "data", name + ".json");

    internal static readonly ParticleProfile Bursts = new(Data("particles"));
    internal static readonly SoundProfile<Harbor, Order> Sounds = new(Data("sounds"),
        ["buy", "goal", "launch", "parcel"], _ => (game, emit) =>
        {
            long tick = game.Tick - 1;
            var day = game.Day;
            if (tick == day.Bought) emit("buy");
            if (tick == day.Cleared) emit("goal");
            if (tick == day.Launched) emit("launch");
            if (tick == day.Delivered) emit("parcel");
        })
    {
        Music = _ => "lanterns"
    };

    static Harbor Load(string json)
    {
        var game = new Harbor(json);
        var route = game.Route;
        foreach (string lang in new[] { "ko", "en" })
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(Data("languages/" + lang)));
            var labels = doc.RootElement.GetProperty("strings");
            void Check(string path, string key)
            {
                if (string.IsNullOrWhiteSpace(key) || !labels.TryGetProperty(key, out var label) ||
                    label.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(label.GetString()))
                    throw new InvalidDataException($"languages/{lang}.json $.strings['{key}'] missing for level.json $.resources['dew.route'].{path}");
            }
            for (int i = 0; i < route.Trays.Length; i++) Check($"trays[{i}].label", route.Trays[i].Label);
            for (int i = 0; i < route.Coats.Length; i++) Check($"coats[{i}].label", route.Coats[i].Label);
            for (int i = 0; i < route.Goals.Length; i++) Check($"goals[{i}].label", route.Goals[i].Label);
            Check("departureLabel", route.DepartureLabel);
        }
        return game;
    }

    [STAThread]
    static int Main(string[] args)
    {
        Desk? desk = null;
        PlaySession<Harbor, Order> Start(Harbor game, Recording<Order>? tape, Action<string> play)
        {
            desk = new(game, new Store(), tape);
            return desk.Session(play);
        }
        var controls = new InputProfile<Order>(Data("input"), ["restart", "close"], [], _ => default);
        var images = new ImageProfile(Data("images"));
        var cli = new GameCli<Harbor, Order>
        {
            DefaultScene = Data("level"), Load = file => Load(File.ReadAllText(file)),
            LoadSceneText = (json, _) => Load(json),
            RegisterComponents = Harbor.Register, Inspect = (game, _) => game.Summary(),
            Controls = controls, Expansion = new CanvasExpansion(Canvas),
            Ui = new(Data("ui"), Canvas, Board.Bind, Board.Press)
            {
                Languages = new("ko"), DrawElement = Board.Paint
            },
            Images = images, Sounds = Sounds, Particles = Bursts,
            DrawFrame = Board.Draw,
            Render = Offscreen.Command(),
            Window = SdlWindow.Command<Harbor, Order>("Dewpost", Canvas, controls, Start, Sounds.Load, images: images)
        };
        int result;
        bool saved = true;
        try { result = cli.RunApp(args); }
        finally { if (desk != null) saved = desk.Flush(Console.Error); }
        return !saved && result == 0 ? 1 : result;
    }
}
