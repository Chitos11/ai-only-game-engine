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
        var sounds = new SoundBank();
        foreach (var (name, file) in Sounds.Load()) sounds.Load(name, file);
        var session = CreateSession(game, recording, name => sounds.Play(name));
        var frame = new Frame2D();
        var window = GameWindow.WithControls("RELAY", RelayFrame.Canvas, game.TickRate, Controls, session.Step,
            g => Draw(g, session.Current(), frame), session.Restart);
        window.Disposed += (_, _) => sounds.Dispose();
        return window;
    }
}
