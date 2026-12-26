using Engine.Core;
using Engine.Rendering;
using Engine.Windows;
using Starter;

internal static partial class Program
{
    private static readonly Size Size = DemoFrame.Size;

    private static void Draw(Graphics g, Demo game, Frame2D frame)
    {
        DemoFrame.Draw(game, frame);
        frame.End();
        FrameRenderer.Draw(g, frame);
    }

    private static void Draw(Graphics g, Demo game) => Draw(g, game, new());

    private static void Play(Demo game, Recording<Input>? tape)
    {
        ApplicationConfiguration.Initialize();
        var frame = new Frame2D();
        var session = CreateSession(game, tape, _ => { });
        using var window = GameWindow.WithControls("First run", Size, game.TickRate, Controls, session.Step,
            g => Draw(g, session.Current(), frame), session.Restart);
        window.Run();
    }
}
