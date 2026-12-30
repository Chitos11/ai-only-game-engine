using System.Drawing;
using System.Numerics;
using Engine.Cli;
using Engine.Core;
using Engine.Rendering;

namespace Dewpost;

internal sealed partial class Board
{
    static readonly Color Night = Color.FromArgb(14, 24, 49), Mint = Color.FromArgb(119, 241, 213),
        Coral = Color.FromArgb(255, 185, 134), Ice = Color.FromArgb(226, 239, 255),
        Blue = Color.FromArgb(43, 65, 103), Dim = Color.FromArgb(165, 190, 220);

    static readonly Particle[] Buffer = new Particle[ParticleEffect.Limit];

    public static void Draw(Harbor game, Frame2D f)
    {
        var size = f.CanvasSize;
        f.Begin(size.Width, size.Height);
        f.SpriteRegion("sky", new(0, 0, size.Width, size.Height));
        int x = (size.Width - 688) / 2, y = (size.Height - 880) / 2;
        float bob = 9 * MathF.Sin(game.Tick * .09f);
        if (x >= 175)
        {
            float width = Math.Min(x, 430);
            f.SpriteRegion("airship", new((x-width)/2, size.Height*.22f + bob, width, width*1.25f));
            f.SpriteRegion("station", new(size.Width-(x+width)/2, size.Height*.31f, width, width*1.25f));
        }
        else if (y >= 100)
        {
            float width = Math.Min(y, 210);
            f.SpriteRegion("airship", new(size.Width*.5f-width/2, -width*.1f + bob, width, width*1.25f));
            f.SpriteRegion("station", new(size.Width*.5f-width/2, size.Height-y, width, width*1.25f));
        }
        f.Rectangle(new(x-3, y-3, 694, 886), Color.FromArgb(92, Mint));
        f.Rectangle(new(x, y, 688, 880), Night);
        f.Rectangle(new(x+10, y+9, 668, 121), Color.FromArgb(24, 42, 72));
        f.Rectangle(new(x+10, y+9, 4, 121), Mint);
        f.Rectangle(new(x+10, y+191, 668, 3), Blue);
        if (game.Book.Goal < game.Route.Goals.Length)
        {
            var goal = game.Route.Goals[game.Book.Goal];
            float progress = Math.Min(1, (float)game.Value(goal) / goal.Target);
            f.Rectangle(new(x+10, y+191, 668 * progress, 3), Coral);
        }
        var d = game.Day;
        var clock = new GameClock(tick: game.Tick);
        void Spray(string key, long start, int dx, int dy)
        {
            if (start < 0 || game.Tick - start > 9) return;
            var origin = new Vector2(x + dx, y + dy);
            Program.Bursts.Load().Draw(f, new ParticleEmitter(key, start, origin, 0, (uint)start),
                clock, 0, Harbor.Hz, Buffer, origin);
        }
        Spray("droplets", d.Bought, 433, 97);
        Spray("stars", d.Cleared, 655, 184);
        Spray("stars", d.Launched, 32, 184);
        Spray("droplets", d.Delivered, 433, 97);
        long age = game.Tick - d.Rise;
        if (age is >= 0 and < 6 && d.Raised is > 0 and < 10_000_000_000)
            f.Text($"+{d.Raised}", new(x+8, y+107-7*age, 147, 30), "Segoe UI", 16,
                Color.FromArgb((int)(255 - 35 * age), Coral));
    }

    public static bool Paint(Frame2D f, UiElement e)
    {
        var rect = e.Bounds;
        string name = e.Name.Split('/')[^1];
        if (e.Kind == "list") return false;
        if (e.Kind == "box")
        {
            if (name == "letter")
            {
                f.Rectangle(rect, Color.FromArgb(216, Night));
                f.Rectangle(Rectangle.Inflate(rect, -18, -172), Blue);
            }
            if (name == "card")
            {
                f.Rectangle(rect, Color.FromArgb(26, 44, 76));
                var index = e.Name.Split('/')[1].Split('-')[1];
                int number = int.Parse(index);
                bool coating = e.Name.StartsWith("coats/", StringComparison.Ordinal);
                Color color = coating ? number % 2 == 0 ? Dim : Coral : Mint;
                f.Rectangle(new(rect.X+9, rect.Y+20, 36, 34), color);
                f.Rectangle(new(rect.X+9, rect.Y+22, 36, 1), Blue);
                f.Rectangle(new(rect.X+9, rect.Y+51, 36, 1), Blue);
                f.Text($"{(coating ? number / 2 : number)+1:D2}", new(rect.X+9, rect.Y+20, 36, 34),
                    "Segoe UI", 15, Night, true);
            }
            return true;
        }
        bool button = e.Kind == "button";
        bool active = e.Text.StartsWith('●') || name is "collect" or "launch" or "sail";
        bool warning = name is "erase" or "confirm" or "reset";
        if (button)
        {
            Color baseColor = !e.Enabled ? Color.FromArgb(36, 53, 85) :
                warning ? Coral : active ? Mint : e.Hovered ? Color.FromArgb(64, 100, 146) : Blue;
            f.Rectangle(rect, e.Focused ? Color.White : name == "back" ? Dim : baseColor);
            f.Rectangle(Rectangle.Inflate(rect, -3, -3), e.Pressed ? Coral : baseColor);
        }
        if (name == "goal") f.Rectangle(rect, Color.FromArgb(36, 50, 74));
        Color ink = !e.Enabled ? Dim : button && (warning || active) ? Night : name switch
        {
            "rate" or "balance" or "title" or "permanent" => Mint,
            "goal" or "notice" or "stamps" or "heading" or "port" => Coral,
            "footer" or "yield" or "cost" or "help" => Dim,
            _ => Ice
        };
        int size = name switch
        {
            "balance" or "heading" or "port" => 29,
            "collect" or "line1" => 21,
            "yield" => 15,
            "footer" or "notice" or "buy" or "coat" or "cost" => 16,
            "stamps" or "help" => 17,
            "goal" or "line2" or "voyage" or "name" or "title" => 19,
            "permanent" => 20, _ => 18
        };
        f.Text(e.Text, rect, "Segoe UI", size, ink);
        return true;
    }
}
