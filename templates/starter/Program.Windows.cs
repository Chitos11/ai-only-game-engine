using Engine.Core;
using Engine.Rendering;
using Engine.Windows;
using Starter;

internal static partial class Program
{
    private static readonly Size Size = DemoFrame.Size;

    private static void Draw(Graphics g, Demo game, Frame2D frame, SpriteBitmaps sprites)
    {
        try { DemoFrame.Draw(game, frame); }
        catch (SpriteImageException e) { e.Tick = game.Tick; throw; }
        frame.End();
        FrameRenderer.Draw(g, frame, sprites.Get);
    }

    private static void Capture(Demo game, string path)
    {
        var images = Images.Load();
        var frame = new Frame2D { Images = images };
        using var sprites = new SpriteBitmaps(images);
        GameWindow.SavePng(Size, path, g => Draw(g, game, frame, sprites));
    }

    private static void Play(Demo game, Recording<Input>? tape)
    {
        ApplicationConfiguration.Initialize();
        var images = Images.Load();
        var frame = new Frame2D { Images = images };
        using var sprites = new SpriteBitmaps(images);
        var session = CreateSession(game, tape, _ => { });
        using var window = GameWindow.WithControls("First run", Size, game.TickRate, Controls, session.Step,
            g => Draw(g, session.Current(), frame, sprites), session.Restart);
        window.Run();
    }
}
