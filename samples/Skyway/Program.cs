using Engine.Cli;
using Engine.Core;
using Engine.Windows;

namespace Skyway;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args) => new GameCli<SkyGame, Drive>
    {
        SceneType = typeof(Course),
        RegisterComponents = SkyGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Load = path => new SkyGame(GameJson.Read<Course>(path)),
        Inspect = (game, id) => game.Snapshot(id),
        Renderers = ["auto", "gpu", "warp", "cpu"],
        OpenView = SkyView.Open
    }.Run(args.Length == 0 ? ["play"] : args);

    internal static void Play(SkyView view, SkyGame game, Recording<Drive>? tape)
    {
        ApplicationConfiguration.Initialize();
        using var audio = new SoundBank();
        audio.Load("core", Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"));
        bool paused = false;
        GameWindow window = null!;
        void Restart()
        {
            game = new SkyGame(game.Course);
            tape?.Clear();
            paused = false;
        }
        void Step(IReadOnlySet<Keys> keys)
        {
            if (window.Pressed(Keys.M)) audio.Muted = !audio.Muted;
            if (window.Pressed(Keys.P) || window.Clicked(SkyView.Pause))
            {
                if (game.Finished) Restart();
                else paused = !paused;
                return;
            }
            if (paused || game.Finished) return;
            int Axis(Keys a, Keys b) => keys.Contains(a) || keys.Contains(b) ? 1 : 0;
            var input = new Drive(Axis(Keys.D, Keys.Right) - Axis(Keys.A, Keys.Left),
                Axis(Keys.S, Keys.Down) - Axis(Keys.W, Keys.Up));
            int before = game.Collected;
            tape?.Append(input);
            game.Step(input);
            if (game.Collected > before) audio.Play("core");
        }
        using var host = new GameWindow("SKYWAY", SkyView.Size, game.TickRate, Step,
            g => view.Draw(g, game, paused, window.Pointer, audio.Muted), Restart);
        window = host;
        window.Run();
    }
}
