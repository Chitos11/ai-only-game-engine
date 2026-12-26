using Engine.Cli;
using Engine.Controls;
#if WINDOWS
using Engine.Windows;
#endif
using Starter;

internal static partial class Program
{
    private static readonly InputProfile<Input> Controls = new(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"),
        ["right", "restart", "close"], [],
        state => new Input(state.Down("right")));

    [STAThread]
    private static int Main(string[] args) => new GameCli<Demo, Input>
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        RegisterComponents = Demo.RegisterComponents,
        Load = file => new Demo(File.ReadAllText(file)),
        Inspect = (game, id) => game.Snapshot(id),
        Render = Engine.Gpu.Offscreen.Command(),
        DrawFrame = DemoFrame.Draw,
#if WINDOWS
        Play = Play,
        Capture = (game, path) => GameWindow.SavePng(Size, path, g => Draw(g, game))
#endif
    }.RunApp(args);
}
