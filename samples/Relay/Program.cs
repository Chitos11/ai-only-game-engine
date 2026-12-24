using Engine.Cli;
using Engine.Core;
using Engine.Windows;

namespace Relay;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        return new GameCli<RelayGame, Move>
        {
            DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
            SceneType = typeof(Level),
            RegisterComponents = RelayGame.RegisterComponents,
            Load = path => new RelayGame(GameJson.Read<Level>(path)),
            Inspect = (game, id) => game.Snapshot(id),
            Play = Play,
            Capture = (game, path) => GameWindow.SavePng(RelayView.Canvas, path, g => RelayView.Draw(g, game))
        }.Run(args.Length == 0 ? ["play"] : args);
    }

    private static void Play(RelayGame game, Recording<Move>? recording)
    {
        ApplicationConfiguration.Initialize();
        using var window = CreateWindow(game, recording);
        window.Run();
    }

    private static GameWindow CreateWindow(RelayGame game, Recording<Move>? recording)
    {
        bool started = false;
        var sounds = new SoundBank();
        sounds.Load("pickup", Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"));
        var window = new GameWindow("RELAY", RelayView.Canvas, game.TickRate, keys =>
        {
            int Held(Keys a, Keys b) => keys.Contains(a) || keys.Contains(b) ? 1 : 0;
            var move = new Move(Held(Keys.D, Keys.Right) - Held(Keys.A, Keys.Left),
                Held(Keys.S, Keys.Down) - Held(Keys.W, Keys.Up));
            started |= move != default;
            if (!started || game.Finished) return;
            recording?.Append(move);
            int before = game.Collected;
            game.Step(move);
            if (game.Collected > before) sounds.Play("pickup");
        }, g => RelayView.Draw(g, game), () =>
        {
            game = new RelayGame(game.Level);
            recording?.Clear();
            started = false;
        });
        window.KeyDown += (_, e) => { if (e.KeyCode == Keys.M) sounds.Muted = !sounds.Muted; };
        window.Disposed += (_, _) => sounds.Dispose();
        return window;
    }
}
