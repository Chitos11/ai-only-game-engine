using System.Drawing;
using Engine.Rendering;

namespace Skyway;

internal static class SkyFrame
{
    public const int Width = 1024, Height = 576;
    public static readonly Size Size = new(Width, Height + 60);
    public static readonly RectangleF Pause = new(878, 21, 124, 40);
    public const string TitleFace = "Segoe UI Bold Italic";
    private static readonly Color Ink = Color.FromArgb(22, 29, 59);
    private static readonly Color Mint = Color.FromArgb(92, 255, 228);
    private static readonly Color Honey = Color.FromArgb(255, 218, 91);

    public static void Draw(SkyGame game, Frame2D ui, bool paused = false, PointF? pointer = null, bool muted = false)
    {
        ui.Begin(Size.Width, Size.Height);
        var scene = new RectangleF(0, 0, Width, Height);
        using (ui.Group(name: "scene3d", pixelated: true))
            ui.Sprite("scene3d", scene, scene);

        void Label(string value, RectangleF box, Color color, Alignment align = Alignment.Center) =>
            ui.Text(value, box, "Malgun Gothic", 16, color, bold: true, align: align);

        using (ui.Group(name: "title"))
        {
            ui.Rectangle(new(22, 21, 188, 40), Ink);
            ui.Rectangle(new(22, 21, 6, 40), Mint);
            ui.Text("SKYWAY", new(29, 20, 132, 40), TitleFace, 26, Color.White, bold: true);
            ui.Text("01", new(157, 21, 44, 40), "Consolas", 21, Mint, bold: true);
        }
        using (ui.Group(name: "score"))
        {
            ui.Rectangle(new(706, 21, 164, 40), Ink);
            ui.Text($"CORE  {game.Collected} / {game.Total}", new(706, 21, 164, 40), "Consolas", 21, Honey, bold: true);
        }
        using (ui.Group(name: "pause"))
        {
            bool hot = pointer is { } p && Pause.Contains(p);
            ui.Rectangle(Pause, hot ? Mint : Ink);
            Label(game.Finished ? "다시 시작" : paused ? "계속하기" : "일시정지  P", Pause, hot ? Ink : Mint);
        }
        ui.Rectangle(new(0, Height, Width, 60), Ink);
        using (ui.Group(name: "progress"))
        {
            ui.Rectangle(new(0, Height - 4, Width, 4), Color.FromArgb(54, 65, 106));
            ui.Rectangle(new(0, Height - 4, Width * ((float)game.Collected / game.Total), 4), Mint);
        }
        using (ui.Group(name: "objective"))
            Label(game.Collected == game.Total ? "관문이 열렸습니다. 결승선으로 이동하세요." : "황금 코어를 모두 모아 관문에 도착하세요.",
                new(24, Height, 450, 60), Color.White, Alignment.Near);
        using (ui.Group(name: "controls"))
            Label($"WASD / 방향키   이동      R   재시작      M   소리 {(muted ? "꺼짐" : "켜짐")}      ESC   종료",
                new(430, Height, Width - 456, 60), Mint, Alignment.Far);

        if (!paused && !game.Finished) return;
        using var overlay = ui.Group(name: "result");
        ui.Rectangle(scene, Color.FromArgb(92, 12, 15, 38));
        ui.Rectangle(new(306, 223, 412, 130), Ink);
        ui.Rectangle(new(306, 223, 412, 5), game.Status == Flight.Fell ? Color.Coral : Mint);
        ui.Text(game.Status switch { Flight.Won => "FLIGHT COMPLETE", Flight.Fell => "OFF COURSE", _ => "PAUSED" },
            new(306, 241, 412, 50), TitleFace, 26, Honey, bold: true);
        Label(paused ? "P 키를 눌러 계속하기" : "R 키를 눌러 다시 시작", new(306, 288, 412, 42), Color.White);
    }
}
