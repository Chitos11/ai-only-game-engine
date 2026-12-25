using System.Drawing;
using Engine.Rendering;

namespace Starter;

internal static class DemoFrame
{
    public static readonly Size Size = new(800, 450);

    public static void Draw(Demo game, Frame2D frame)
    {
        frame.Begin(Size.Width, Size.Height);
        var mint = Color.FromArgb(82, 241, 203);
        frame.Rectangle(new(0, 0, 800, 450), Color.FromArgb(11, 19, 34));
        frame.Text(game.Finished ? "Goal reached! Press R to restart" : "Hold D or → to reach the goal",
            new(0, 90, 800, 60), "Segoe UI", 25, Color.White, bold: true);
        float fraction = (float)game.X / game.Goal;
        using (frame.Group(name: "progress"))
        {
            frame.Rectangle(new(100, 278, 600, 6), Color.SlateGray);
            frame.Rectangle(new(100, 278, 600 * Math.Clamp(fraction, 0, 1), 6), mint);
        }
        using (frame.Group(name: "goal"))
            frame.Rectangle(new(688, 208, 24, 65), Color.Gold);
        using (frame.Group(game.World.Entities[0].Id, "player"))
            frame.Rectangle(new(84 + 600 * fraction, 241, 32, 32), mint);
    }
}
