global using Engine.Models;
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using Engine.Controls;

namespace Skyway;

internal static partial class Program
{
    internal static readonly ModelProfile Models = new(Path.Combine(AppContext.BaseDirectory, "data", "models.json"));

    private static readonly InputProfile<Drive> Controls = new(
        Path.Combine(AppContext.BaseDirectory, "data", "input.json"),
        ["pause", "mute", "restart", "close"], ["moveX", "moveZ"],
        state => new Drive(state.Direction("moveX"), state.Direction("moveZ")));

    private static readonly SoundProfile<SkyGame, Drive> Sounds = SkySounds.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "sounds.json"));

    private static readonly SceneProfile<SkyGame> View = SceneProfile.Create<SkyGame>(
        SkyFrame.Width, SkyFrame.Height, (game, renderer) => new SkyScene(renderer).Draw(game));

    static void Scene(FrameDevice device, Func<SkyGame> current) =>
        device.RegisterScene("scene3d", View.Width, View.Height, renderer => View.Draw(current(), renderer));

    static PlaySession<SkyGame, Drive> CreateSession(SkyGame game, Recording<Drive>? tape, Action<string> play)
    {
        var track = Sounds.Start(game);
        bool paused = false, clicked = false;
        var levels = new AudioLevels();
        System.Drawing.PointF? pointer = null;
        void Restart()
        {
            game = game.Restart();
            track = Sounds.Start(game);
            tape?.Clear();
            clicked = paused = false;
        }
        void Step(ControlState actions, Drive input)
        {
            if (actions.Pressed("mute")) levels.Muted = !levels.Muted;
            bool pause = actions.Pressed("pause") || clicked;
            clicked = false;
            if (pause)
            {
                if (game.Finished) Restart();
                else paused = !paused;
                return;
            }
            if (paused || game.Finished) return;
            tape?.Append(input);
            game.Step(input);
            foreach (string sound in track.Collect())
                if (!levels.Muted) play(sound);
        }
        return new(() => game, Step, Restart, (current, frame) => SkyFrame.Draw(current, frame, paused, pointer, levels.Muted))
        {
            Levels = levels,
            Music = () => track.Music,
            Paused = () => paused,
            Replace = (next, inputs) =>
            {
                track = Sounds.Start(next);
                (game, tape) = (next, inputs);
                clicked = false;
            },
            Click = position => clicked = SkyFrame.Pause.Contains(position),
            Pointer = position => pointer = position
        };
    }

    [STAThread]
    private static int Main(string[] args) => new GameCli<SkyGame, Drive>
    {
        RegisterComponents = SkyGame.RegisterComponents,
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Sounds = Sounds,
        Models = Models,
        Scene3D = View,
        Load = SkyGame.Load,
        LoadSceneText = (json, _) => new SkyGame(json),
        Inspect = (game, id) => game.Snapshot(id),
        DrawFrame = (game, frame) => SkyFrame.Draw(game, frame),
        Render = Offscreen.Command<SkyGame>((device, game) => Scene(device, () => game)),
        Window = SdlWindow.Command<SkyGame, Drive>("SKYWAY", SkyFrame.Size, Controls, CreateSession, Sounds.Load, registerScene: Scene),
#if WINDOWS
        Renderers = ["auto", "gpu", "warp", "cpu"],
        OpenView = SkyView.Open
#endif
    }.RunApp(args);
}
