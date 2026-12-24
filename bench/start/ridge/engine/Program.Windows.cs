using Engine.Core;
using Engine.Windows;
using Starter;

internal static partial class Program
{
    private static readonly Size Size = new(800, 300);

    private static void Play(Demo game, Recording<Input>? tape)
    {
        ApplicationConfiguration.Initialize();
        using var window = new GameWindow("Ridge", Size, game.TickRate, keys =>
        {
            if (game.Finished) return;
            var input = new Input(keys.Contains(Keys.Right), keys.Contains(Keys.Left),
                                  keys.Contains(Keys.Up), keys.Contains(Keys.P));
            tape?.Append(input);
            game.Step(input);
        }, g => Draw(g, game), () => { game = game.Restart(); tape?.Clear(); });
        window.Run();
    }

    private static void Draw(Graphics g, Demo game)
    {
        g.Clear(Color.MidnightBlue);
        g.FillRectangle(Brushes.SlateGray, 0, 232, 800, 25);
        foreach (var entity in game.World.Entities)
        {
            if (entity.Id == "wall") continue;
            var marker = entity.Get<Marker>();
            var p = entity.Id == "player" ? game.Player.Center : marker.Point;
            if (!marker.Taken)
                g.DrawString(entity.Id, SystemFonts.DefaultFont, Brushes.White, 24 + p.X * 20, (p.Y - 30) * 20);
        }
        g.DrawString($"Stage {game.Stage} / Score {game.Score} / Shield {game.Shield}",
                     SystemFonts.DefaultFont, Brushes.Gold, 10, 10);
    }
}
