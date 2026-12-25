using Engine.Core;
using Engine.Rendering;
using Engine.Windows;

namespace Relay;

internal static partial class Program
{
    private static void Draw(Graphics g, RelayGame game, Frame2D frame)
    {
        RelayFrame.Draw(game, frame);
        frame.End();
        FrameRenderer.Draw(g, frame);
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
        var frame = new Frame2D();
        var window = new GameWindow("RELAY", RelayFrame.Canvas, game.TickRate, keys =>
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
        }, g => Draw(g, game, frame), () =>
        {
            game = game.Restart();
            recording?.Clear();
            started = false;
        });
        window.KeyDown += (_, e) => { if (e.KeyCode == Keys.M) sounds.Muted = !sounds.Muted; };
        window.Disposed += (_, _) => sounds.Dispose();
        return window;
    }
}
