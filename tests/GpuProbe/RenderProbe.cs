using Engine.Gpu;
using Starter;
using Sunpost;

internal static class RenderProbe
{
    // Independent of the CLI, replay options, PNG encoder and game registration callbacks.
    internal static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        if (OperatingSystem.IsLinux()) SDL3.SDL.SetHint("SDL_VIDEO_DRIVER", "offscreen");
        using var device = new FrameDevice();
        device.RegisterImage("courier", 100, 20, CourierArt.Rgba());
        byte[] bytes = File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf");
        foreach (string family in new[] { "Segoe UI", "Malgun Gothic", "Consolas" })
            device.RegisterFont(family, bytes);
        device.AddFallbackFont("Segoe UI");
        foreach (var scene in Scenes.All().Where(s => s.Name is "relay" or "sunpost"))
            File.WriteAllBytes(Path.Combine(directory, scene.Name + ".rgba"), device.Render(scene.Frame).Rgba);
        var demo = new Demo(File.ReadAllText("templates/starter/data/level.json"));
        var starter = new Engine.Rendering.Frame2D();
        DemoFrame.Draw(demo, starter);
        starter.End();
        File.WriteAllBytes(Path.Combine(directory, "starter.rgba"), device.Render(starter).Rgba);
        SkyTests.FullFrame(directory);
        CheckHangul(device);
    }

    static void CheckHangul(FrameDevice device)
    {
        const int columns = 64, rows = 16, width = 26, height = 28;
        const int page = columns * rows, stride = width * columns;
        string syllables = "한글" + new string(Enumerable.Range(0xac00, 11172).Select(i => (char)i).ToArray());
        for (int start = 0; start < syllables.Length; start += page)
        {
            var text = syllables.Substring(start, Math.Min(page, syllables.Length - start));
            var list = Scenes.List(f =>
            {
                f.Rectangle(new(0, 0, stride, height * rows), Color.Black);
                for (int i = 0; i < text.Length; ++i)
                    f.Text(text[i].ToString(), new(i % columns * width, i / columns * height, width, height),
                        "Malgun Gothic", 18, Color.White);
            }, stride, height * rows);
            var result = device.Render(list);
            if (result.SkippedText + result.TruncatedLines + result.MissingCodePoints.Count > 0)
                throw new Exception($"Hangul coverage failed at page {start / page}");
            for (int i = 0; i < text.Length; ++i)
            {
                int cell = (i / columns * height * stride) + i % columns * width;
                int ink = 0;
                for (int y = 0; y < height; ++y)
                    for (int x = 0; x < width; ++x)
                        if (result.Rgba[4 * (cell + y * stride + x)] > 32) ink++;
                if (ink == 0) throw new Exception($"Blank character U+{(int)text[i]:X4}");
            }
        }
        Console.WriteLine("Hangul sample and 11172 syllables rendered");
    }
}
