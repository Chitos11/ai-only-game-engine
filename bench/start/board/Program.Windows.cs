using Engine.Core;
using Engine.Windows;
using Starter;

internal static partial class Program
{
    private static readonly Size Size = new(800, 360);

    private static void Play(Demo game, Recording<Input>? tape)
    {
        ApplicationConfiguration.Initialize();
        using var window = new GameWindow("Delivery", Size, game.TickRate, keys =>
        {
            if (game.Finished) return;
            var input = new Input(keys.Contains(Keys.Right), keys.Contains(Keys.Left),
                                  keys.Contains(Keys.Up), keys.Contains(Keys.Down));
            tape?.Append(input);
            game.Step(input);
        }, g => Draw(g, game), () => { game = game.Restart(); tape?.Clear(); });
        window.Run();
    }

    private static void Draw(Graphics g, Demo game)
    {
        g.Clear(Color.MidnightBlue);
        foreach (var entity in game.World.Entities)
        {
            var tile = entity.Get<Tile>();
            if (!tile.Taken)
                g.DrawString(entity.Id, SystemFonts.DefaultFont, Brushes.White, tile.X * 86 + 10, tile.Y * 88 + 60);
        }
        g.DrawString($"Score {game.Score} / Lives {game.Lives}", SystemFonts.DefaultFont, Brushes.Gold, 10, 10);
    }
}
