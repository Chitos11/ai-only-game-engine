using Engine.Cli;
using Engine.Controls;

namespace Skyway;

internal static partial class Program
{
    private static readonly InputProfile<Drive> Controls = new(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"),
        ["pause", "mute", "restart", "close"], ["moveX", "moveZ"],
        state => new Drive(state.Direction("moveX"), state.Direction("moveZ")));

    private static readonly SoundProfile<SkyGame, Drive> Sounds = SkySounds.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "sounds.json"));

    [STAThread]
    private static int Main(string[] args) => new GameCli<SkyGame, Drive>
    {
        RegisterComponents = SkyGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Sounds = Sounds,
        Load = SkyGame.Load,
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = (game, frame) => SkyFrame.Draw(game, frame),
#if WINDOWS
        Renderers = ["auto", "gpu", "warp", "cpu"],
        OpenView = SkyView.Open
#endif
    }.RunApp(args);
}
