using System.Drawing;
using Engine.Rendering;
using System.Numerics;
using Engine.TwoD;

namespace Relay;

internal sealed class RelayMotion
{
    readonly Dictionary<string, Vector2> previous = new();

    internal void Clear() => previous.Clear();

    internal void Remember(RelayGame game)
    {
        foreach (var entity in game.Actors)
            previous[entity.Id] = entity.Get<CircleBody2D>().Position;
    }

    internal Vector2 At(string id, Vector2 position, double fraction)
    {
        // The fastest drone moves ten pixels per axis per tick. Snap larger jumps.
        if (!previous.TryGetValue(id, out var start) || Vector2.DistanceSquared(start, position) > 15 * 15)
            return position;
        return Vector2.Lerp(start, position, (float)fraction);
    }
}

internal static class RelayFrame
{
    internal static readonly Size Canvas = new(1200, 760);
    private static readonly Color Ink = Color.FromArgb(7, 14, 27);
    private static readonly Color Ice = Color.FromArgb(228, 241, 255);
    private static readonly Color Muted = Color.FromArgb(146, 170, 199);
    private static readonly Color Mint = Color.FromArgb(72, 250, 216);
    private static readonly Color Gold = Color.FromArgb(255, 207, 87);
    private static readonly Color Red = Color.FromArgb(255, 83, 108);

    internal static void Draw(RelayGame game, Frame2D g) => Draw(game, g, null, 0);

    internal static void Draw(RelayGame game, Frame2D g, RelayMotion? motion, double fraction)
    {
        g.Begin(Canvas.Width, Canvas.Height);
        g.Rectangle(new(0, 0, Canvas.Width, Canvas.Height), Ink);
        using (g.Group(name: "hud")) DrawHud(g, game);
        using var field = g.Translate(40, 112);
        int w = (int)game.Area.Size.X, h = (int)game.Area.Size.Y;
        using (g.Clip(new(0, 0, w, h)))
        {
            using (g.Group(name: "grid")) DrawGrid(g, w, h);
            foreach (var entity in game.Actors)
            {
                var actor = entity.Get<Actor>();
                var body = entity.Get<CircleBody2D>();
                using var group = g.Group(entity.Id, actor.Kind switch
                {
                    Kind.Node => "node", Kind.Drone => "drone", _ => "ship"
                });
                var position = game.Finished || motion == null ? body.Position : motion.At(entity.Id, body.Position, fraction);
                using var local = g.Translate(position.X, position.Y);
                if (actor.Kind == Kind.Node) DrawNode(g, actor.Collected, game.Tick);
                else if (actor.Kind == Kind.Drone) DrawDrone(g, body.Velocity);
                else DrawShip(g, body.Velocity, game.Tick);
            }
            if (game.Finished)
            {
                using var overlay = g.Group(name: "result");
                g.Rectangle(new(0, 0, w, h), Color.FromArgb(182, Ink));
                string title = game.Status switch
                {
                    Outcome.Won => "수집 완료",
                    Outcome.Timeout => "시간 초과",
                    _ => "드론 충돌"
                };
                Text(g, title, w / 2, h / 2 - 22, 50, game.Status == Outcome.Won ? Mint : Red, "Malgun Gothic");
                Text(g, "R 키를 눌러 다시 시작하세요", w / 2, h / 2 + 43, 19, Ice, "Malgun Gothic");
            }
        }
        using var border = g.Group(name: "border");
        g.Rectangle(new(0, 0, w, h), Color.FromArgb(46, 75, 100), 1);
        foreach (int x in new[] { 0, w })
        foreach (int y in new[] { 0, h })
            g.Lines(Color.FromArgb(161, Mint), 2, [new(x == 0 ? 20 : x - 20, y), new(x, y), new(x, y == 0 ? 20 : y - 20)]);
    }

    private static void DrawHud(Frame2D g, RelayGame game)
    {
        for (int i = 0; i < 3; i++)
        {
            int x = 40 + i * 16;
            g.Polygon(Color.FromArgb(255 - 64 * i, Mint), new(x, 73), new(x + 13, 39),
                new(x + 24, 39), new(x + 11, 73));
        }
        Text(g, "RELAY", 171, 54, 38, Ice, "Segoe UI");
        Text(g, "SECTOR  01", 315, 58, 17, Muted);
        Text(g, "수집", 763, 56, 17, Muted, "Malgun Gothic");
        g.Polygon(Gold, new(819, 44), new(829, 56), new(819, 68), new(809, 56));
        Text(g, $"{game.Collected} / {game.Total}", 897, 58, 30, Gold);
        g.Lines(Color.FromArgb(46, 75, 100), 2, [new(976, 38), new(976, 74)]);
        var timeColor = game.TicksLeft <= game.TickRate * 5 ? Red : Ice;
        g.Ellipse(new(1014, 44, 24, 24), timeColor, 2);
        g.Lines(timeColor, 2, [new(1026, 48), new(1026, 56), new(1032, 60)]);
        var time = TimeSpan.FromSeconds((double)game.TicksLeft / game.TickRate);
        Text(g, $"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}", 1106, 58, 30, timeColor);

        Text(g, "WASD", 64, 716, 18, Mint);
        Text(g, "또는 방향키로 이동", 175, 714, 16, Ice, "Malgun Gothic");
        Text(g, "R", 283, 716, 18, Mint);
        Text(g, "다시 시작", 333, 714, 16, Ice, "Malgun Gothic");
        Text(g, "ESC", 419, 716, 18, Mint);
        Text(g, "종료", 463, 714, 16, Ice, "Malgun Gothic");
        Text(g, "붉은 드론을 피해 노란 코어를 모두 모으세요", 990, 714, 17, Muted, "Malgun Gothic");
    }

    private static void DrawGrid(Frame2D g, int w, int h)
    {
        g.LinearGradient(new(0, 0, w, h), Color.FromArgb(11, 32, 49), Color.FromArgb(17, 21, 46), 25f);
        var grid = Color.FromArgb(22, 110, 158, 196);
        var cross = Color.FromArgb(85, 112, 151, 180);
        for (int x = 0; x < w; x += 40) g.Lines(grid, 1, [new(x, 0), new(x, h)]);
        for (int y = 0; y < h; y += 40) g.Lines(grid, 1, [new(0, y), new(w, y)]);
        for (int x = 80; x < w; x += 160)
        for (int y = 40; y < h; y += 120)
        {
            g.Lines(cross, 1, [new(x - 3, y), new(x + 3, y)]);
            g.Lines(cross, 1, [new(x, y - 3), new(x, y + 3)]);
        }
        var radar = Color.FromArgb(30, 110, 158, 196);
        for (int r = 110; r < 500; r += 120)
            g.Ellipse(new(w / 2 - r, h / 2 - r, 2 * r, 2 * r), radar, 1, [6, 7]);
    }

    private static void DrawShip(Frame2D g, Vector2 v, long tick)
    {
        Glow(g, Mint, 52);
        if (tick == 0) Text(g, "YOU", 0, -40, 14, Mint);
        using var rotation = g.Rotate(MathF.Atan2(v.Y, v.X) * 180 / MathF.PI);
        if (v != Vector2.Zero)
        {
            float tail = -37 - 6 * MathF.Sin(tick * 0.7f);
            g.Polygon(Color.FromArgb(110, Mint), new(-8, -6), new(tail, 0), new(-8, 6));
            g.Polygon(Ice, new(-9, -3), new(-25, 0), new(-9, 3));
        }
        g.Polygon(Mint, new(22, 0), new(-15, 15), new(-8, 0), new(-15, -15));
        g.Polygon(Ice, new(22, 0), new(-8, 0), new(-15, -15));
        g.Polygon(Ink, new(6, 0), new(-7, -5), new(-4, 0), new(-7, 5));
    }

    private static void DrawNode(Frame2D g, bool collected, long tick)
    {
        if (collected)
        {
            var ring = Color.FromArgb(93, Mint);
            g.Ellipse(new(-12, -12, 24, 24), ring, 2);
            g.Lines(ring, 2, [new(-6, 0), new(-1, 5), new(6, -4)]);
            return;
        }
        Glow(g, Gold, 46);
        var arc = Color.FromArgb(155, Gold);
        for (int i = 0; i < 4; i++) g.Arc(new(-21, -21, 42, 42), 24 + tick % 360 + 90 * i, 42, arc, 2);
        g.Polygon(Gold, new(0, -15), new(12, 0), new(0, 15), new(-12, 0));
        g.Polygon(Color.FromArgb(255, 250, 190), new(0, -15), new(0, 6), new(-12, 0));
        g.Polygon(Color.FromArgb(235, 141, 42), new(0, 6), new(12, 0), new(0, 15));
    }

    private static void DrawDrone(Frame2D g, Vector2 v)
    {
        Glow(g, Red, 55);
        using var rotation = g.Rotate(MathF.Atan2(v.Y, v.X) * 180 / MathF.PI);
        if (v != Vector2.Zero)
        {
            g.LinearGradient(new(-76, -7, 62, 14), Color.FromArgb(0, Red), Color.FromArgb(95, Red),
                new(-77, 0), new(-10, 0));
        }
        g.Polygon(Red, new(-17, -9), new(0, -19), new(17, -9), new(17, 9), new(0, 19), new(-17, 9));
        g.Polygon(Ink, new(-13, -7), new(0, -14), new(13, -7), new(13, 7), new(0, 14), new(-13, 7));
        g.Polygon(Red, new(-6, -8), new(9, 0), new(-6, 8), new(-2, 0));
        g.Polygon(Red, new(21, -6), new(27, 0), new(21, 6));
    }

    private static void Glow(Frame2D g, Color color, float radius)
    {
        g.RadialGradient(new(-radius, -radius, 2 * radius, 2 * radius),
            Color.FromArgb(89, color), Color.FromArgb(0, color));
    }

    private static void Text(Frame2D g, string value, float x, float y, float size, Color color, string font = "Consolas")
    {
        // The original drawing anchor is the center. Only queries use this reference box.
        float width = value.Length * size;
        g.Text(value, new(x - width / 2, y - size, width, size * 2), font, size, color, bold: true, pointAnchor: true);
    }
}
