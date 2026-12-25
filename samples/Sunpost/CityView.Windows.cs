using System.Drawing.Drawing2D;
using System.Numerics;
using Engine.TwoD;
using Engine.Windows;
using Engine.Rendering;

namespace Sunpost;

internal sealed class CityView : IDisposable
{
    public static readonly Size Size = new(960, 640);
    public static readonly RectangleF Pause = new(807, 24, 128, 40);
    private static readonly Color Plum = Color.FromArgb(39, 29, 65);
    private static readonly Color Light = Color.FromArgb(255, 244, 209);
    private static readonly Color Gold = Color.FromArgb(255, 194, 83);
    private static readonly SpriteClip Stride = new(0, 4, 5);
    private readonly SpriteSheet _courier = CourierArt.Create();
    private readonly Font _big = new("Segoe UI", 28, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _label = new("Malgun Gothic", 16, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _digits = new("Consolas", 22, FontStyle.Bold, GraphicsUnit.Pixel);

    private readonly Frame2D _frame = new();

    public void Draw(Graphics g, CourierGame game, bool paused = false, PointF? pointer = null, string note = "")
    {
        CityFrame.Draw(game, _frame, paused, pointer, note);
        _frame.End();
        FrameRenderer.Draw(g, _frame, ResolveImage);
    }

    private Image ResolveImage(string name) => name == "courier" ? _courier.Image :
        throw new InvalidOperationException($"Unknown sprite '{name}'.");

    private void DrawBaseline(Graphics g, CourierGame game, bool paused = false, PointF? pointer = null, string note = "")
    {
        var ui = new Canvas2D(g);
        var scene = g.Save();
        g.SmoothingMode = SmoothingMode.None;
        g.SetClip(new RectangleF(0, 0, 960, 576), CombineMode.Intersect);
        g.ScaleTransform(3, 3);
        DrawSky(g, ui, game.Camera.Center.X - 160, game.Tick);
        var view = game.Camera.Transform;
        view.Translation = Vector2.Round(view.Translation);
        using (ui.Transform(view))
        {
            DrawRoofs(g, ui, game);
            foreach (var letter in game.World.Read<Letter>())
            {
                if (letter.Taken) continue;
                var p = letter.Position;
                DrawLetter(ui, (int)p.X, (int)p.Y - 6 + (int)MathF.Round(2 * MathF.Sin((game.Tick + p.X) / 15)));
            }
            int x = (int)game.Destination.X, y = (int)game.Destination.Y;
            ui.Fill(new(x - 2, y - 6, 4, 14), Plum);
            ui.Fill(new(x - 8, y - 14, 16, 12), Plum);
            ui.Fill(new(x - 7, y - 13, 14, 9), Color.Tomato);
            ui.Fill(new(x - 5, y - 10, 10, 2), Plum);
            ui.Fill(new(x + 6, y - 20, 2, 13), Plum);
            ui.Fill(new(x + 8, y - 20, 7, 5), Gold);
            var at = game.Player.Center;
            int frame = !game.Grounded ? 4 : game.Player.Velocity.X == 0 ? 0 : Stride.Frame(game.Tick);
            ui.Sprite(_courier, frame, new(MathF.Round(at.X) - 10, MathF.Round(at.Y) - 13, 20, 20), game.Facing < 0);
        }
        g.Restore(scene);
        DrawHud(ui, game, paused, pointer, note);
    }

    private static void DrawSky(Graphics g, Canvas2D ui, float scroll, long tick)
    {
        using var gradient = new LinearGradientBrush(new Rectangle(0, 0, 320, 192),
            Color.FromArgb(99, 87, 166), Color.FromArgb(255, 198, 119), 90f);
        gradient.InterpolationColors = new ColorBlend
        {
            Colors = [Color.FromArgb(103, 92, 174), Color.FromArgb(226, 130, 145),
                Color.FromArgb(255, 192, 112), Color.FromArgb(255, 221, 156)],
            Positions = [0f, 0.42f, 0.71f, 1f]
        };
        g.FillRectangle(gradient, 0, 0, 320, 192);
        int sun = 235 - (int)(scroll * 0.08f);
        using var haze = new SolidBrush(Color.FromArgb(36, 255, 222, 120));
        using var disc = new SolidBrush(Color.FromArgb(255, 235, 165));
        g.FillEllipse(haze, sun - 42, 41, 84, 84);
        g.FillEllipse(haze, sun - 35, 48, 70, 70);
        g.FillEllipse(disc, sun - 27, 56, 54, 54);
        for (int i = 0; i < 36; i++)
            ui.Fill(new((i * 37) % 320, 18 + (i * 13) % 50, 1, 1), Color.FromArgb(162, Light));
        for (int i = 0; i < 9; i++)
        {
            int x = (int)((i * 87 + 780 - (tick / 14 + scroll * 0.12f) % 390) % 390) - 60;
            int y = 34 + i * 29 % 66;
            Color cloud = Color.FromArgb(167, 255, 196, 166);
            ui.Fill(new(x, y, 48, 2), cloud);
            ui.Fill(new(x + 8, y - 3, 31, 3), cloud);
            ui.Fill(new(x + 14, y - 5, 13, 2), cloud);
            ui.Fill(new(x + 52, y + 3, 10, 1), cloud);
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
                ui.Fill(new(x, y, width, 192 - y), wall);
                ui.Fill(new(x + 2, y - 4, width / 2, 4), wall);
                if (i % 4 == 1) ui.Fill(new(x + 6, y - 15, 1, 14), wall);
                for (int wy = y + 5; wy < 186; wy += 7)
                for (int wx = 3; wx < width - 2; wx += 5)
                    if ((i + wy + wx) % 3 != 0)
                        ui.Fill(new(x + wx, wy, 2, 3), Color.FromArgb(98 + layer * 32, 255, 198, 125));
            }
        }
    }

    private static void DrawRoofs(Graphics g, Canvas2D ui, CourierGame game)
    {
        int left = (int)game.Camera.Center.X - 175;
        var brick = Color.FromArgb(88, 49, 86);
        for (int col = Math.Max(0, left / 16); col < Math.Min(game.Map.Columns, left / 16 + 24); col++)
        for (int row = 0; row < game.Map.Rows; row++)
        {
            if (game.Map[col, row] != '#' || (row > 0 && game.Map[col, row - 1] == '#')) continue;
            int x = col * 16, y = row * 16;
            ui.Fill(new(x, y, 16, 192), Plum);
            ui.Fill(new(x, y, 16, 2), Light);
            ui.Fill(new(x, y + 2, 15, 4), Color.FromArgb(209, 84, 78));
            ui.Fill(new(x, y + 6, 16, 2), brick);
            for (int j = 0; j < 3; j++)
            {
                int wy = y + 14 + 20 * j;
                ui.Fill(new(x + 2, wy, 12, 16), brick);
                ui.Fill(new(x + 3, wy + 1, 10, 14), Color.FromArgb(24, 27, 63));
                if ((col * 3 + j) % 5 < 2)
                {
                    ui.Fill(new(x + 4, wy + 2, 3, 10), Gold);
                    ui.Fill(new(x + 9, wy + 2, 3, 10), Color.Salmon);
                    ui.Fill(new(x + 4, wy + 6, 8, 1), brick);
                }
            }
            if (col % 7 != 0) continue;
            ui.Fill(new(x + 5, y - 31, 2, 31), Plum);
            ui.Fill(new(x + 3, y - 32, 12, 2), Plum);
            ui.Fill(new(x + 9, y - 30, 6, 2), Light);
            using var halo = new SolidBrush(Color.FromArgb(65, Gold));
            g.FillEllipse(halo, x + 5, y - 36, 14, 14);
        }
    }

    private static void DrawLetter(Canvas2D ui, int x, int y)
    {
        ui.Fill(new(x - 6, y - 4, 12, 9), Plum);
        ui.Fill(new(x - 5, y - 3, 10, 7), Gold);
        for (int i = 0; i < 5; i++)
        {
            ui.Fill(new(x - 5 + i, y - 3, 1, i + 1), Light);
            ui.Fill(new(x + 4 - i, y - 3, 1, i + 1), Light);
        }
        ui.Fill(new(x - 1, y, 2, 2), Color.Crimson);
        ui.Fill(new(x + 7, y - 8, 1, 5), Light);
        ui.Fill(new(x + 5, y - 6, 5, 1), Light);
    }

    private void DrawHud(Canvas2D ui, CourierGame game, bool paused, PointF? pointer, string note)
    {
        ui.Fill(new(24, 24, 310, 56), Plum);
        ui.Label("SUNPOST", new(36, 21, 150, 56), _big, Light);
        ui.Label($"✉  {game.Taken} / {game.Total}", new(190, 21, 127, 56), _digits, Gold);
        ui.Bar(new(24, 76, 310, 4), (float)game.Taken / game.Total, Gold, Color.FromArgb(94, 68, 115));
        ui.Label($"{game.TicksLeft / 60.0:0.0} s", new(676, 24, 122, 40), _digits, Light);
        ui.Button(game.Finished ? "다시 시작" : paused ? "계속하기" : "일시 정지", Pause, _label, Light, Plum, pointer);
        ui.Fill(new(0, 576, 960, 64), Plum);
        ui.Label("A D  이동     SPACE  점프     R  재시작     F5  저장     F9  불러오기     P  일시 정지     M  소리", new(0, 576, 960, 64), _label, Light);
        if (paused || game.Finished)
        {
            ui.Fill(new(0, 90, 960, 486), Color.FromArgb(90, Plum));
            ui.Fill(new(265, 222, 430, 132), Plum);
            string title = game.Status switch { Delivery.Fell => "옥상 아래로 떨어졌어요", Delivery.Delivered => "배달 완료!",
                Delivery.Late => "배달 시간 초과", _ => "일시 정지" };
            ui.Label(title, new(270, 239, 420, 50), _big, Gold);
            ui.Label(paused ? "P 키로 계속하기" : "R 키로 다시 시작", new(270, 288, 420, 45), _label, Light);
        }
        if (game.Tick == 0 && !paused && note == "") note = $"편지 {game.Total}개를 모아 우체통에 배달하세요";
        if (note != "")
        {
            ui.Fill(new(283, 504, 394, 42), Plum);
            ui.Label(note, new(283, 504, 394, 42), _label, Light);
        }
    }

    public void Dispose()
    {
        _big.Dispose();
        _label.Dispose();
        _digits.Dispose();
        _courier.Dispose();
    }
}
