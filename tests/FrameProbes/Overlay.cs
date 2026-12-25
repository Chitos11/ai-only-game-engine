// Compiled only in disposable Windows projects from the two SDKs.
using Engine.Rendering;
using Engine.Windows;
#if SUNPOST
using Sunpost;
#else
using Skyway;
#endif

internal static class Overlay
{
    [STAThread]
    private static void Main(string[] args)
    {
        string level = Path.Combine(AppContext.BaseDirectory, "data", "level.json");
        string FileName(string name) => Path.Combine(args[0], $"{name}-{args[1]}.png");
#if SUNPOST
        var game = CourierGame.Load(level);
        using var view = new CityView();
        GameWindow.SavePng(CityView.Size, FileName("sunpost-paused"), g => view.Draw(g, game, paused: true));
        GameWindow.SavePng(CityView.Size, FileName("sunpost-hover"), g => view.Draw(g, game, pointer: new(840, 40)));
        GameWindow.SavePng(CityView.Size, FileName("sunpost-note"), g => view.Draw(g, game, note: "진행 상황 저장 완료"));
        CheckEmpty(args[1]);
#else
        var game = SkyGame.Load(level);
        foreach (var mode in new[] { "cpu", "warp" })
        {
            using var view = SkyView.Open(mode, null);
            string Name(string state) => FileName($"skyway-{mode}-{state}");
            GameWindow.SavePng(SkyView.Size, Name("paused"), g => view.Draw(g, game, paused: true));
            GameWindow.SavePng(SkyView.Size, Name("hover"), g => view.Draw(g, game, pointer: new(940, 40)));
            GameWindow.SavePng(SkyView.Size, Name("muted"), g => view.Draw(g, game, muted: true));
        }
#endif
    }

#if SUNPOST
    private static void CheckEmpty(string label)
    {
        for (int axis = 0; axis < 2; ++axis)
        foreach (var draw in EmptyShapes.Cases(axis))
        {
            var frame = new Frame2D();
            frame.Begin(32, 32);
            draw(frame);
            frame.End();
            using var target = new Bitmap(32, 32);
            using var source = new Bitmap(16, 16);
            string result = "blank";
            try
            {
                using (var g = Graphics.FromImage(target)) FrameRenderer.Draw(g, frame, _ => source);
                for (int y = 0; y < target.Height; ++y)
                    for (int x = 0; x < target.Width; ++x)
                        if (target.GetPixel(x, y).A > 0) result = "painted";
            }
            catch (Exception ex) when (label == "before")
            {
                result = ex.GetType().Name;
            }
            bool visible = frame[0].Visible(32, 32);
            Console.WriteLine($"empty {label} {axis} {frame[0].Kind} {result} visible={visible}");
            if (label == "after" && (result != "blank" || visible)) throw new Exception("Nonempty output");
        }
    }
#endif
}
