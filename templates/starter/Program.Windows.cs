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
        using var window = new GameWindow("First run", Size, game.TickRate, keys =>
        {
            var input = new Input(keys.Contains(Keys.Right) || keys.Contains(Keys.D));
            if (game.Finished || game.Tick == 0 && !input.Right) return;
            tape?.Append(input);
            game.Step(input);
        }, g => Draw(g, game, frame), () => { game = game.Restart(); tape?.Clear(); });
        window.Run();
    }
}
