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
        foreach (var (name, file) in Sounds.Load()) sounds.Load(name, file);
        var track = Sounds.Start(game);
        var frame = new Frame2D();
        var window = GameWindow.WithControls("RELAY", RelayFrame.Canvas, game.TickRate, Controls, (actions, move) =>
        {
            if (actions.Pressed("mute")) sounds.Muted = !sounds.Muted;
            started |= move != default;
            if (!started || game.Finished) return;
            recording?.Append(move);
            game.Step(move);
            foreach (string sound in track.Collect()) sounds.Play(sound);
        }, g => Draw(g, game, frame), () =>
        {
            game = game.Restart();
            track = Sounds.Start(game);
            recording?.Clear();
            started = false;
        });
        window.Disposed += (_, _) => sounds.Dispose();
        return window;
    }
}
