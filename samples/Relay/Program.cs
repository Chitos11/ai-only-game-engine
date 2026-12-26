using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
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

    private static readonly SoundProfile<RelayGame, Move> Sounds = RelaySounds.Create(
        Path.Combine(AppContext.BaseDirectory, "data", "sounds.json"));

    private static PlaySession<RelayGame, Move> CreateSession(RelayGame game, Recording<Move>? tape, Action<string> play)
    {
        bool started = false;
        var levels = new AudioLevels();
        var track = Sounds.Start(game);
        var motion = new RelayMotion();
        void Step(ControlState actions, Move move)
        {
            if (actions.Pressed("mute")) levels.Muted = !levels.Muted;
            started |= move != default;
            if (!started || game.Finished) return;
            motion.Remember(game);
            tape?.Append(move);
            game.Step(move);
            foreach (string sound in track.Collect())
                if (!levels.Muted) play(sound);
        }
        void Restart()
        {
            game = game.Restart();
            motion.Clear();
            track = Sounds.Start(game);
            tape?.Clear();
            started = false;
        }
        return new(() => game, Step, Restart, RelayFrame.Draw)
        {
            Levels = levels,
            Music = () => track.Music,
            Replace = (next, inputs) =>
            {
                track = Sounds.Start(next);
                (game, tape) = (next, inputs);
                motion.Clear();
                started = game.Tick != 0;
            },
            DrawBetweenTicks = (frame, fraction) => RelayFrame.Draw(game, frame, motion, fraction)
        };
    }

    [STAThread]
    private static int Main(string[] args) => new GameCli<RelayGame, Move>
    {
        DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
        Controls = Controls,
        Sounds = Sounds,
        RegisterComponents = RelayGame.RegisterComponents,
        Load = RelayGame.Load,
        LoadSceneText = (json, _) => new RelayGame(json),
        Inspect = (game, id) => game.Snapshot(id),
        Render = Engine.Gpu.Offscreen.Command(),
        DrawFrame = RelayFrame.Draw,
        Window = SdlWindow.Command<RelayGame, Move>("RELAY", RelayFrame.Canvas, Controls, CreateSession, Sounds.Load),
#if WINDOWS
        Play = Play,
        Capture = (game, path) => GameWindow.SavePng(RelayFrame.Canvas, path, g => Draw(g, game, new()))
#endif
    }.RunApp(args);
}
