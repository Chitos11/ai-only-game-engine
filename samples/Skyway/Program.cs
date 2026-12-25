using Engine.Cli;

namespace Skyway;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args) => new GameCli<SkyGame, Drive>
    {
        RegisterComponents = SkyGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Load = SkyGame.Load,
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = (game, frame) => SkyFrame.Draw(game, frame),
#if WINDOWS
        Renderers = ["auto", "gpu", "warp", "cpu"],
        OpenView = SkyView.Open
#endif
    }.RunApp(args);
}
