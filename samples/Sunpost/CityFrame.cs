using System.Drawing;
using System.Numerics;
using Engine.TwoD;
using Engine.Rendering;

namespace Sunpost;

internal sealed class CityMotion
{
    Vector2 player, camera;
    long previous = -1;

    public void Remember(CourierGame game) =>
        (player, camera, previous) = (game.Player.Center, game.Camera.Center, game.Tick);

    public void Clear() => previous = -1;

    public (Vector2 Player, Vector2 Camera) Sample(CourierGame game, double fraction)
    {
        var p = game.Player.Center;
        var c = game.Camera.Center;
        // At 60 Hz the courier can move at most 2 horizontally and 6 vertically.
        if (previous < 0 || previous + 1 != game.Tick || game.Finished ||
            Vector2.DistanceSquared(player, p) > 64 || Vector2.DistanceSquared(camera, c) > 64)
            return (p, c);
        float t = (float)fraction;
        return (Vector2.Lerp(player, p, t), Vector2.Lerp(camera, c, t));
    }
}

internal static class CityFrame
{
    public static readonly Size Size = new(960, 640);
    public static readonly RectangleF Pause = new(807, 24, 128, 40);
    private static readonly Color Plum = Color.FromArgb(39, 29, 65);
    private static readonly Color Light = Color.FromArgb(255, 244, 209);
    private static readonly Color Gold = Color.FromArgb(255, 194, 83);
    private static readonly SpriteClip Stride = new(0, 4, 5);

    public static void Draw(CourierGame game, Frame2D ui, bool paused = false, PointF? pointer = null, string note = "",
        CityMotion? motion = null, double fraction = 1)
    {
        ui.Begin(Size.Width, Size.Height);
        using (ui.Group(smooth: false, pixelated: true))
        using (ui.Clip(new(0, 0, 960, 576)))
        using (ui.Transform(Matrix3x2.CreateScale(3)))
        {
            var (player, center) = motion?.Sample(game, fraction) ?? (game.Player.Center, game.Camera.Center);
            DrawSky(ui, center.X - 160, game.Tick);
            var view = game.Camera.Transform;
            if (motion == null || paused || game.Finished)
            {
                view.Translation = Vector2.Round(view.Translation);
                player = Vector2.Round(player);
            }
            else view.Translation += game.Camera.Center - center;
            using (ui.Transform(view)) DrawWorld(ui, game, player, center.X);
        }
        DrawHud(ui, game, paused, pointer, note);
    }

    private static void DrawWorld(Frame2D ui, CourierGame game, Vector2 at, float cameraX)
    {
        DrawRoofs(ui, game, cameraX);
        foreach (var entity in game.World.Entities)
        {
            if (!entity.Has<Letter>()) continue;
            var letter = entity.Get<Letter>();
            if (letter.Taken) continue;
            var p = letter.Position;
            using (ui.Group(entity.Id, "letter"))
                DrawLetter(ui, (int)p.X, (int)p.Y - 6 + (int)MathF.Round(2 * MathF.Sin((game.Tick + p.X) / 15)));
        }
        using (ui.Group(game.World.Entities.Single(e => e.Has<Postbox>()).Id, "postbox"))
        {
            int x = (int)game.Destination.X, y = (int)game.Destination.Y;
            ui.Rectangle(new(x - 2, y - 6, 4, 14), Plum);
            ui.Rectangle(new(x - 8, y - 14, 16, 12), Plum);
            ui.Rectangle(new(x - 7, y - 13, 14, 9), Color.Tomato);
            ui.Rectangle(new(x - 5, y - 10, 10, 2), Plum);
            ui.Rectangle(new(x + 6, y - 20, 2, 13), Plum);
            ui.Rectangle(new(x + 8, y - 20, 7, 5), Gold);
        }
        using (ui.Group(game.World.Entities.Single(e => e.Has<BoxBody2D>()).Id, "player"))
        {
            int frame = !game.Grounded ? 4 : game.Player.Velocity.X == 0 ? 0 : Stride.Frame(game.Tick);
            ui.Sprite("courier", new(frame * 20, 0, 20, 20),
                new(at.X - 10, at.Y - 13, 20, 20), flipX: game.Facing < 0);
        }
    }

    private static void DrawSky(Frame2D ui, float scroll, long tick)
    {
        ui.LinearGradient(new(0, 0, 320, 192), 90,
            new(0, Color.FromArgb(103, 92, 174)), new(.42f, Color.FromArgb(226, 130, 145)),
            new(.71f, Color.FromArgb(255, 192, 112)), new(1, Color.FromArgb(255, 221, 156)));
        int sun = 235 - (int)(scroll * 0.08f);
        var haze = Color.FromArgb(36, 255, 222, 120);
        ui.Ellipse(new(sun - 42, 41, 84, 84), haze);
        ui.Ellipse(new(sun - 35, 48, 70, 70), haze);
        ui.Ellipse(new(sun - 27, 56, 54, 54), Color.FromArgb(255, 235, 165));
        for (int i = 0; i < 36; i++)
            ui.Rectangle(new((i * 37) % 320, 18 + (i * 13) % 50, 1, 1), Color.FromArgb(162, Light));
        for (int i = 0; i < 9; i++)
        {
            int x = (int)((i * 87 + 780 - (tick / 14 + scroll * 0.12f) % 390) % 390) - 60;
            int y = 34 + i * 29 % 66;
            Color cloud = Color.FromArgb(167, 255, 196, 166);
            ui.Rectangle(new(x, y, 48, 2), cloud);
            ui.Rectangle(new(x + 8, y - 3, 31, 3), cloud);
            ui.Rectangle(new(x + 14, y - 5, 13, 2), cloud);
            ui.Rectangle(new(x + 52, y + 3, 10, 1), cloud);
        }
        for (int layer = 0; layer < 3; layer++)
        {
            int shift = (int)(scroll * (0.16f + layer * 0.16f));
            int width = 13 + layer * 5;
            Color wall = layer switch { 0 => Color.FromArgb(196, 115, 137),
                1 => Color.FromArgb(137, 91, 138), _ => Color.FromArgb(79, 64, 113) };
            for (int i = shift / width; i <= (shift + 320) / width; i++)
            {
                int x = i * width - shift;
                int y = 90 + 19 * layer + (i * 17 + 3 * i * i) % 34;
                ui.Rectangle(new(x, y, width, 192 - y), wall);
                ui.Rectangle(new(x + 2, y - 4, width / 2, 4), wall);
                if (i % 4 == 1) ui.Rectangle(new(x + 6, y - 15, 1, 14), wall);
                for (int wy = y + 5; wy < 186; wy += 7)
                for (int wx = 3; wx < width - 2; wx += 5)
                    if ((i + wy + wx) % 3 != 0)
                        ui.Rectangle(new(x + wx, wy, 2, 3), Color.FromArgb(98 + layer * 32, 255, 198, 125));
            }
        }
    }

    private static void DrawRoofs(Frame2D ui, CourierGame game, float cameraX)
    {
        int left = (int)cameraX - 175;
        var brick = Color.FromArgb(88, 49, 86);
        for (int col = Math.Max(0, left / 16); col < Math.Min(game.Map.Columns, left / 16 + 24); col++)
        for (int row = 0; row < game.Map.Rows; row++)
        {
            if (game.Map[col, row] != '#' || (row > 0 && game.Map[col, row - 1] == '#')) continue;
            int x = col * 16, y = row * 16;
            ui.Rectangle(new(x, y, 16, 192), Plum);
            ui.Rectangle(new(x, y, 16, 2), Light);
            ui.Rectangle(new(x, y + 2, 15, 4), Color.FromArgb(209, 84, 78));
            ui.Rectangle(new(x, y + 6, 16, 2), brick);
            for (int j = 0; j < 3; j++)
            {
                int wy = y + 14 + 20 * j;
                ui.Rectangle(new(x + 2, wy, 12, 16), brick);
                ui.Rectangle(new(x + 3, wy + 1, 10, 14), Color.FromArgb(24, 27, 63));
                if ((col * 3 + j) % 5 < 2)
                {
                    ui.Rectangle(new(x + 4, wy + 2, 3, 10), Gold);
                    ui.Rectangle(new(x + 9, wy + 2, 3, 10), Color.Salmon);
                    ui.Rectangle(new(x + 4, wy + 6, 8, 1), brick);
                }
            }
            if (col % 7 != 0) continue;
            ui.Rectangle(new(x + 5, y - 31, 2, 31), Plum);
            ui.Rectangle(new(x + 3, y - 32, 12, 2), Plum);
            ui.Rectangle(new(x + 9, y - 30, 6, 2), Light);
            ui.Ellipse(new(x + 5, y - 36, 14, 14), Color.FromArgb(65, Gold));
        }
    }

    private static void DrawLetter(Frame2D ui, int x, int y)
    {
        ui.Rectangle(new(x - 6, y - 4, 12, 9), Plum);
        ui.Rectangle(new(x - 5, y - 3, 10, 7), Gold);
        for (int i = 0; i < 5; i++)
        {
            ui.Rectangle(new(x - 5 + i, y - 3, 1, i + 1), Light);
            ui.Rectangle(new(x + 4 - i, y - 3, 1, i + 1), Light);
        }
        ui.Rectangle(new(x - 1, y, 2, 2), Color.Crimson);
        ui.Rectangle(new(x + 7, y - 8, 1, 5), Light);
        ui.Rectangle(new(x + 5, y - 6, 5, 1), Light);
    }

    private static void DrawHud(Frame2D ui, CourierGame game, bool paused, PointF? pointer, string note)
    {
        void Label(string text, RectangleF box, Color color) =>
            ui.Text(text, box, "Malgun Gothic", 16, color, bold: true);

        using (ui.Group(name: "score"))
        {
            ui.Rectangle(new(24, 24, 310, 56), Plum);
            ui.Text("SUNPOST", new(28, 21, 166, 56), "Segoe UI", 28, Light, bold: true);
            using (ui.Translate(213, 49))
            using (ui.Transform(Matrix3x2.CreateScale(1.8f)))
                DrawLetter(ui, 0, 0);
            ui.Text($"{game.Taken} / {game.Total}", new(230, 21, 87, 56), "Consolas", 22, Gold, bold: true);
            ui.Rectangle(new(24, 76, 310, 4), Color.FromArgb(94, 68, 115));
            ui.Rectangle(new(24, 76, 310 * ((float)game.Taken / game.Total), 4), Gold);
        }
        using (ui.Group(name: "time"))
            ui.Text(FormattableString.Invariant($"{game.TicksLeft / 60.0:0.0} s"),
                new(676, 24, 122, 40), "Consolas", 22, Light, bold: true);
        using (ui.Group(name: "pause"))
        {
            bool hot = pointer is { } p && Pause.Contains(p);
            ui.Rectangle(Pause, hot ? Light : Plum);
            Label(game.Finished ? "다시 시작" : paused ? "계속하기" : "일시 정지", Pause, hot ? Plum : Light);
        }
        using (ui.Group(name: "controls"))
        {
            ui.Rectangle(new(0, 576, 960, 64), Plum);
            Label("A D  이동     SPACE  점프     R  재시작     F5  저장     F9  불러오기     P  일시 정지     M  소리",
                new(0, 576, 960, 64), Light);
        }
        if (paused || game.Finished)
        {
            using var overlay = ui.Group(name: "result");
            ui.Rectangle(new(0, 90, 960, 486), Color.FromArgb(90, Plum));
            ui.Rectangle(new(265, 222, 430, 132), Plum);
            string title = game.Status switch { Delivery.Fell => "옥상 아래로 떨어졌어요", Delivery.Delivered => "배달 완료!",
                Delivery.Late => "배달 시간 초과", _ => "일시 정지" };
            ui.Text(title, new(270, 239, 420, 50), "Segoe UI", 28, Gold, bold: true);
            Label(paused ? "P 키로 계속하기" : "R 키로 다시 시작", new(270, 288, 420, 45), Light);
        }
        if (game.Tick == 0 && !paused && note == "") note = $"편지 {game.Total}개를 모아 우체통에 배달하세요";
        if (note != "")
        {
            using var message = ui.Group(name: "note");
            ui.Rectangle(new(283, 504, 394, 42), Plum);
            Label(note, new(283, 504, 394, 42), Light);
        }
    }
}
