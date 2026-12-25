using Engine.Cli;
using Engine.Controls;
#if WINDOWS
using Engine.Windows;
#endif

namespace Relay;

internal static partial class Program
{
    private static readonly InputProfile<Move> Controls = new(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"),
        ["mute", "restart", "close"], ["moveX", "moveY"],
        state => new Move(state.Direction("moveX"), state.Direction("moveY")));

    [STAThread]
    private static int Main(string[] args) => new GameCli<RelayGame, Move>
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        RegisterComponents = RelayGame.RegisterComponents,
        Load = RelayGame.Load,
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = RelayFrame.Draw,
#if WINDOWS
        Play = Play,
        Capture = (game, path) => GameWindow.SavePng(RelayFrame.Canvas, path, g => Draw(g, game, new()))
#endif
    }.RunApp(args);
}
