using Engine.Cli;
using Engine.Controls;
#if WINDOWS
using Engine.Windows;
#endif
using Input = Sunpost.Control;

namespace Sunpost;

internal static partial class Program
{
    private static readonly InputProfile<Input> Controls = CourierControls.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"));

    private static readonly SoundProfile<CourierGame, Control> Sounds = CourierSounds.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "sounds.json"));

    [STAThread]
    private static int Main(string[] args) => new GameCli<CourierGame, Input>
    {
        RegisterComponents = CourierGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Sounds = Sounds,
        Load = CourierGame.Load,
        Inspect = (game, id) => game.Snapshot(id),
        Render = Engine.Gpu.Offscreen.Command(device => device.RegisterImage("courier", 100, 20, CourierArt.Rgba())),
        DrawFrame = (game, frame) => CityFrame.Draw(game, frame),
#if WINDOWS
        Capture = (game, path) =>
        {
            using var view = new CityView();
            GameWindow.SavePng(CityView.Size, path, g => view.Draw(g, game));
        },
        Play = Play
#endif
    }.RunApp(args);
}
