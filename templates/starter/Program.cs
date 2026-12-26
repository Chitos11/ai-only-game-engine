using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using Engine.Controls;
#if WINDOWS
using Engine.Windows;
#endif
using Starter;

internal static partial class Program
{
    private static readonly ImageProfile Images = new(Path.Combine(AppContext.BaseDirectory, "data", "images.json"));
    private static readonly InputProfile<Input> Controls = new(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"),
        ["right", "restart", "close"], [],
        state => new Input(state.Down("right")));

    private static PlaySession<Demo, Input> CreateSession(Demo game, Recording<Input>? tape, Action<string> play)
    {
        void Step(ControlState actions, Input input)
        {
            if (game.Finished || game.Tick == 0 && !input.Right) return;
            tape?.Append(input);
            game.Step(input);
        }
        void Restart()
        {
            game = game.Restart();
            tape?.Clear();
        }
        return new(() => game, Step, Restart, DemoFrame.Draw)
        {
            Replace = (next, inputs) => (game, tape) = (next, inputs)
        };
    }

    [STAThread]
    private static int Main(string[] args) => new GameCli<Demo, Input>
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Images = Images,
        RegisterComponents = Demo.RegisterComponents,
        Load = file => new Demo(File.ReadAllText(file)),
        LoadSceneText = (json, _) => new Demo(json),
        Inspect = (game, id) => game.Snapshot(id),
        Render = Engine.Gpu.Offscreen.Command(),
        DrawFrame = DemoFrame.Draw,
        Window = SdlWindow.Command<Demo, Input>("First run", DemoFrame.Size, Controls, CreateSession, images: Images),
#if WINDOWS
        Play = Play,
        Capture = Capture
#endif
    }.RunApp(args);
}
