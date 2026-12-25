using Engine.Cli;
#if WINDOWS
using Engine.Windows;
#endif
using Input = Sunpost.Control;

namespace Sunpost;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args) => new GameCli<CourierGame, Input>
    {
        RegisterComponents = CourierGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Load = CourierGame.Load,
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = (game, frame) => CityFrame.Draw(game, frame),
#if WINDOWS
        Capture = (game, path) =>
        {
            using var view = new CityView();
            GameWindow.SavePng(CityView.Size, path, g => view.Draw(g, game));
        },
        Play = Play
#endif
    }.RunApp(FrameArguments(args));

    // The bundled scene calls its player "courier". Preserve real IDs in output and custom scenes.
    private static string[] FrameArguments(string[] args)
    {
        if (args.FirstOrDefault() != "frame" || args.Contains("--scene")) return args;
        int option = Array.IndexOf(args, "--entity");
        if (option < 0 || option + 1 >= args.Length || args[option + 1] != "player") return args;
        var copy = (string[])args.Clone();
        copy[option + 1] = "courier";
        return copy;
    }
}
