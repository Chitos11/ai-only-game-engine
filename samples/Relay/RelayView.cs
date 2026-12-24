using System.Drawing.Drawing2D;
using System.Numerics;
using Engine.TwoD;

namespace Relay;

internal static class RelayView
{
    internal static readonly Size Canvas = new(1200, 760);
    private static readonly Color Ink = Color.FromArgb(7, 14, 27);
    private static readonly Color Ice = Color.FromArgb(228, 241, 255);
    private static readonly Color Muted = Color.FromArgb(146, 170, 199);
    private static readonly Color Mint = Color.FromArgb(72, 250, 216);
    private static readonly Color Gold = Color.FromArgb(255, 207, 87);
    private static readonly Color Red = Color.FromArgb(255, 83, 108);

    internal static void Draw(Graphics g, RelayGame game)
    {
        using var background = new SolidBrush(Ink);
        g.FillRectangle(background, 0, 0, Canvas.Width, Canvas.Height);
        DrawHud(g, game);
        var state = g.Save();
        g.TranslateTransform(40, 112);
        int w = (int)game.Area.Size.X, h = (int)game.Area.Size.Y;
        g.SetClip(new Rectangle(0, 0, w, h));
        DrawGrid(g, w, h);
        foreach (var entity in game.World.Entities)
        {
            var actor = entity.Get<Actor>();
            var body = entity.Get<CircleBody2D>();
            var local = g.Save();
            g.TranslateTransform(body.Position.X, body.Position.Y);
            if (actor.Kind == Kind.Node) DrawNode(g, actor.Collected, game.Tick);
            else if (actor.Kind == Kind.Drone) DrawDrone(g, body.Velocity);
            else DrawShip(g, body.Velocity, game.Tick);
            g.Restore(local);
        }
        if (game.Finished)
        {
            using var veil = new SolidBrush(Color.FromArgb(182, Ink));
            g.FillRectangle(veil, 0, 0, w, h);
            string title = game.Status switch
            {
                Outcome.Won => "수집 완료",
                Outcome.Timeout => "시간 초과",
                _ => "드론 충돌"
            };
            Text(g, title, w / 2, h / 2 - 22, 50, game.Status == Outcome.Won ? Mint : Red, "Malgun Gothic");
            Text(g, "R 키를 눌러 다시 시작하세요", w / 2, h / 2 + 43, 19, Ice, "Malgun Gothic");
        }
        g.ResetClip();
        using var frame = new Pen(Color.FromArgb(46, 75, 100));
        g.DrawRectangle(frame, 0, 0, w, h);
        using var accent = new Pen(Color.FromArgb(161, Mint), 2);
        foreach (int x in new[] { 0, w })
        foreach (int y in new[] { 0, h })
            g.DrawLines(accent, new Point[] { new(x == 0 ? 20 : x - 20, y), new(x, y), new(x, y == 0 ? 20 : y - 20) });
        g.Restore(state);
    }

    private static void DrawHud(Graphics g, RelayGame game)
    {
        for (int i = 0; i < 3; i++)
        {
            int x = 40 + i * 16;
            Polygon(g, Color.FromArgb(255 - 64 * i, Mint), new(x, 73), new(x + 13, 39),
                new(x + 24, 39), new(x + 11, 73));
        }
        Text(g, "RELAY", 171, 54, 38, Ice, "Segoe UI");
        Text(g, "SECTOR  01", 315, 58, 17, Muted);
        Text(g, "수집", 763, 56, 17, Muted, "Malgun Gothic");
        Polygon(g, Gold, new(819, 44), new(829, 56), new(819, 68), new(809, 56));
        Text(g, $"{game.Collected} / {game.Total}", 897, 58, 30, Gold);
        using var line = new Pen(Color.FromArgb(46, 75, 100), 2);
        g.DrawLine(line, 976, 38, 976, 74);
        var timeColor = game.TicksLeft <= game.TickRate * 5 ? Red : Ice;
        using var dial = new Pen(timeColor, 2);
        g.DrawEllipse(dial, 1014, 44, 24, 24);
        g.DrawLines(dial, new Point[] { new(1026, 48), new(1026, 56), new(1032, 60) });
        var time = TimeSpan.FromSeconds((double)game.TicksLeft / game.TickRate);
        Text(g, $"{(int)time.TotalMinutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}", 1106, 58, 30, timeColor);

        Text(g, "WASD", 64, 716, 18, Mint);
        Text(g, "또는 방향키로 이동", 163, 714, 16, Ice, "Malgun Gothic");
        Text(g, "R", 283, 716, 18, Mint);
        Text(g, "다시 시작", 333, 714, 16, Ice, "Malgun Gothic");
        Text(g, "ESC", 419, 716, 18, Mint);
        Text(g, "종료", 463, 714, 16, Ice, "Malgun Gothic");
        Text(g, "붉은 드론을 피해 노란 코어를 모두 모으세요", 990, 714, 17, Muted, "Malgun Gothic");
    }

    private static void DrawGrid(Graphics g, int w, int h)
    {
        using var field = new LinearGradientBrush(new Rectangle(0, 0, w, h),
            Color.FromArgb(11, 32, 49), Color.FromArgb(17, 21, 46), 25f);
        g.FillRectangle(field, 0, 0, w, h);
        using var grid = new Pen(Color.FromArgb(22, 110, 158, 196));
        using var cross = new Pen(Color.FromArgb(85, 112, 151, 180));
        for (int x = 0; x < w; x += 40) g.DrawLine(grid, x, 0, x, h);
        for (int y = 0; y < h; y += 40) g.DrawLine(grid, 0, y, w, y);
        for (int x = 80; x < w; x += 160)
        for (int y = 40; y < h; y += 120)
        {
            g.DrawLine(cross, x - 3, y, x + 3, y);
            g.DrawLine(cross, x, y - 3, x, y + 3);
        }
        using var radar = new Pen(Color.FromArgb(30, 110, 158, 196)) { DashPattern = [6, 7] };
        for (int r = 110; r < 500; r += 120)
            g.DrawEllipse(radar, w / 2 - r, h / 2 - r, 2 * r, 2 * r);
    }

    private static void DrawShip(Graphics g, Vector2 v, long tick)
    {
        Glow(g, Mint, 52);
        if (tick == 0) Text(g, "YOU", 0, -40, 14, Mint);
        g.RotateTransform(MathF.Atan2(v.Y, v.X) * 180 / MathF.PI);
        if (v != Vector2.Zero)
        {
            float tail = -37 - 6 * MathF.Sin(tick * 0.7f);
            Polygon(g, Color.FromArgb(110, Mint), new(-8, -6), new(tail, 0), new(-8, 6));
            Polygon(g, Ice, new(-9, -3), new(-25, 0), new(-9, 3));
        }
        Polygon(g, Mint, new(22, 0), new(-15, 15), new(-8, 0), new(-15, -15));
        Polygon(g, Ice, new(22, 0), new(-8, 0), new(-15, -15));
        Polygon(g, Ink, new(6, 0), new(-7, -5), new(-4, 0), new(-7, 5));
    }

    private static void DrawNode(Graphics g, bool collected, long tick)
    {
        if (collected)
        {
            using var ring = new Pen(Color.FromArgb(93, Mint), 2);
            g.DrawEllipse(ring, -12, -12, 24, 24);
            g.DrawLines(ring, new Point[] { new(-6, 0), new(-1, 5), new(6, -4) });
            return;
        }
        Glow(g, Gold, 46);
        using var arc = new Pen(Color.FromArgb(155, Gold), 2);
        for (int i = 0; i < 4; i++) g.DrawArc(arc, -21, -21, 42, 42, 24 + tick % 360 + 90 * i, 42);
        Polygon(g, Gold, new(0, -15), new(12, 0), new(0, 15), new(-12, 0));
        Polygon(g, Color.FromArgb(255, 250, 190), new(0, -15), new(0, 6), new(-12, 0));
        Polygon(g, Color.FromArgb(235, 141, 42), new(0, 6), new(12, 0), new(0, 15));
    }

    private static void DrawDrone(Graphics g, Vector2 v)
    {
        Glow(g, Red, 55);
        g.RotateTransform(MathF.Atan2(v.Y, v.X) * 180 / MathF.PI);
        if (v != Vector2.Zero)
        {
            using var trail = new LinearGradientBrush(new Point(-77, 0), new Point(-10, 0),
                Color.FromArgb(0, Red), Color.FromArgb(95, Red));
            g.FillRectangle(trail, -76, -7, 62, 14);
        }
        Polygon(g, Red, new(-17, -9), new(0, -19), new(17, -9), new(17, 9), new(0, 19), new(-17, 9));
        Polygon(g, Ink, new(-13, -7), new(0, -14), new(13, -7), new(13, 7), new(0, 14), new(-13, 7));
        Polygon(g, Red, new(-6, -8), new(9, 0), new(-6, 8), new(-2, 0));
        Polygon(g, Red, new(21, -6), new(27, 0), new(21, 6));
    }

    private static void Glow(Graphics g, Color color, float radius)
    {
        using var path = new GraphicsPath();
        path.AddEllipse(-radius, -radius, 2 * radius, 2 * radius);
        using var glow = new PathGradientBrush(path)
        {
            CenterColor = Color.FromArgb(89, color),
            SurroundColors = [Color.FromArgb(0, color)]
        };
        glow.SetSigmaBellShape(1f);
        g.FillPath(glow, path);
    }

    private static void Polygon(Graphics g, Color color, params PointF[] points)
    {
        using var fill = new SolidBrush(color);
        g.FillPolygon(fill, points);
    }

    private static void Text(Graphics g, string value, float x, float y, float size, Color color, string font = "Consolas")
    {
        using var face = new Font(font, size, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var center = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(value, face, brush, x, y, center);
    }
}
