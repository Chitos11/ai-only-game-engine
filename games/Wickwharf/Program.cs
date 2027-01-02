using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Cli;
using Engine.Controls;
using Engine.Gpu;
using Engine.Models;

namespace Wickwharf;

static class Program
{
    internal static string Data(string name) => Path.Combine(AppContext.BaseDirectory,"data",name+".json");
    internal static readonly ModelProfile Models = new(Data("models"));
    static readonly InputProfile<Drive> Controls = new(Data("input"), ["act", "close", "restart"], ["moveX","moveZ"],
        state => new(state.Direction("moveX"), state.Direction("moveZ"), state.Pressed("act")));
    static readonly SoundProfile<Harbour, Drive> Sounds = Bells.Create(Data("sounds"));
    internal static readonly SceneProfile<Harbour> View = SceneProfile.Create<Harbour>(
        Panel.Width, Panel.Height, (game, renderer) => Pier.Draw(game, renderer));

    static void Scene(FrameDevice device, Func<Harbour> current) =>
        device.RegisterScene("scene3d", View.Width, View.Height, renderer => View.Draw(current(), renderer));

    static PlaySession<Harbour, Drive> Session(Harbour game, Recording<Drive>? tape, Action<string> play)
    {
        var track = Sounds.Start(game);
        void Restart()
        {
            game = game.Restart();
            tape?.Clear();
            track = Sounds.Start(game);
        }
        void Step(ControlState _, Drive input)
        {
            if (game.Finished)
            {
                if (!input.Act) return;
                Restart();
            }
            tape?.Append(input);
            game.Step(input);
            foreach (string sound in track.Collect()) play(sound);
        }
        return new(() => game, Step, Restart, Panel.Draw)
        {
            Replace = (next, inputs) =>
            {
                (game,tape) = (next,inputs);
                track = Sounds.Start(game);
            }
        };
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["audit", var output]) return Audit.Run(output);
        var cli = new GameCli<Harbour, Drive>
        {
            RegisterComponents = Harbour.Register,
            DefaultScene = Data("level"),
            Controls = Controls, Sounds = Sounds, Models = Models, Scene3D = View,
            Load = Harbour.Load,
            LoadSceneText = (json, _) => new Harbour(json),
            Inspect = (game, id) => game.Snapshot(id),
            DrawFrame = Panel.Draw,
            Render = Offscreen.Command<Harbour>((device, game) => Scene(device, () => game)),
            Window = SdlWindow.Command<Harbour, Drive>("Wickwharf", Panel.Size, Controls, Session, Sounds.Load, registerScene: Scene)
        };
        if (args is not ["validate", ..]) return cli.RunApp(args);

        // The standalone CLI names the JSON field and entity, but not the scene file.
        // Retain its structured diagnostics and exit status, adding just the basename.
        var stderr = Console.Error;
        using var diagnostic = new StringWriter();
        int code;
        try
        {
            Console.SetError(diagnostic);
            code = cli.RunApp(args);
        }
        finally { Console.SetError(stderr); }
        string message = diagnostic.ToString();
        if (code != 0 && message.TrimStart().StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(message) is JsonObject error && error["errors"] is JsonArray)
                {
                    int i = Array.IndexOf(args, "--scene");
                    error["sceneFile"] = i >= 0 && i+1 < args.Length ? Path.GetFileName(args[i+1]) : "level.json";
                    message = error.ToJsonString() + Environment.NewLine;
                }
            }
            catch (System.Text.Json.JsonException) { /* Preserve unrelated CLI messages. */ }
        }
        stderr.Write(message);
        return code;
    }
}
