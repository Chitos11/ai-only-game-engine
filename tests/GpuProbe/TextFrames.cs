using System.Diagnostics;
using System.Numerics;
using Engine.Gpu;
using Engine.Rendering;

static partial class FontProbe
{
    public static void RegisterLifetime(FrameDevice device)
    {
        device.RegisterFont("Latin", Latin);
        Require(Ink(device.Render(Label("1"))) > 20, "font on recreated device");
    }

    static void RegisterFonts(FrameDevice device)
    {
        device.RegisterFont("Mono", Mono);
        device.RegisterFont("Latin", Latin);
        device.RegisterFont("Latin", Bold, bold: true);
        device.RegisterFont("Korean", Korean);
        device.RegisterFont("Malgun Gothic", Korean);
        device.RegisterFont("Segoe UI", Latin);
        device.RegisterFont("Segoe UI", Font("Lato-Bold"), bold: true);
        device.RegisterFont("Segoe UI Bold Italic", Font("Lato-BoldItalic"), bold: true);
        device.RegisterFont("Consolas", Mono);
        device.RegisterFont("Consolas", Font("DejaVuSansMono-Bold"), bold: true);
        device.AddFallbackFont("Korean");
        device.AddFallbackFont("Latin");
    }

    public static void Render(string output, Dictionary<string, ImageData> images)
    {
        using var device = new FrameDevice();
        foreach (var (name, image) in images) device.RegisterImage(name, image.Width, image.Height, image.Pixels);
        RegisterFonts(device);
        Require(SDL3.TTF.Version() == 3002002, "SDL_ttf version");
        SDL3.TTF.GetFreeTypeVersion(out int a, out int b, out int c);
        SDL3.TTF.GetHarfBuzzVersion(out int d, out int e, out int f);
        Console.WriteLine($"Text SDL_ttf {SDL3.TTF.Version()} FreeType {a}.{b}.{c} HarfBuzz {d}.{e}.{f}");

        foreach (var scene in Samples())
        {
            FramePixels Draw(Frame2D list) => device.Render(list, scene.Width, scene.Height);
            var without = Scenes.WithoutText(scene.Frame);
            var full = Draw(scene.Frame);
            Require(full.SkippedText == 0 && full.MissingFonts.Count == 0 && full.MissingCodePoints.Count == 0 &&
                !Same(full, Draw(without)) && Same(full, Draw(scene.Frame)), "complete and repeatable " + scene.Name);
            Require(full.TruncatedLines == 0, "truncated sample HUD " + scene.Name);
            if (scene.Name == "text-relay") Require(full.DrawCalls <= 30, "RELAY batching");
            Comparison.Record(output, scene, "gpu", full.Rgba);
            Console.WriteLine($"Text sample {scene.Name} labels={scene.Frame.Count - without.Count} draws={full.DrawCalls}" +
                $" skipped={full.SkippedText} truncated={full.TruncatedLines} fallback={full.Fallbacks.Count} synthetic={full.SyntheticBoldFonts.Count}");
            Measure(images, scene, scene.Frame);
            Measure(images, scene, without);
        }

        CheckTransforms(device);
        CheckPixelGrid(device);
        RecordCases(device, output, images);
        Stress(device);
    }

    static IEnumerable<Scene> Samples()
    {
        foreach (var s in Scenes.All())
            if (s.Name is "relay" or "sunpost" or "skyway") yield return s with { Name = "text-" + s.Name };
        var game = new Starter.Demo(File.ReadAllText("templates/starter/data/level.json"));
        var frame = new Frame2D();
        Starter.DemoFrame.Draw(game, frame);
        frame.End();
        yield return new("text-starter", frame, frame.Width, frame.Height);
    }

    static void Measure(Dictionary<string, ImageData> images, Scene scene, Frame2D frame)
    {
        string mode = frame == scene.Frame ? "full" : "no-text";
        AllocationCheck.Zero(() =>
        {
            using var device = new FrameDevice();
            foreach (var (name, image) in images) device.RegisterImage(name, image.Width, image.Height, image.Pixels);
            RegisterFonts(device);
            void Prepare() => device.Prepare(frame, scene.Width, scene.Height);
            for (int i = 0; i < 20; ++i) Prepare();
            var times = new long[101];
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < times.Length; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                Prepare();
                times[i] = Stopwatch.GetTimestamp() - start;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Array.Sort(times);
            Console.WriteLine($"Text cost {scene.Name} {mode} medianUs={times[50] * 1e6 / Stopwatch.Frequency:F2} bytes={bytes / 101d:F2}");
            return bytes;
        }, Console.WriteLine, $"({scene.Name}, {mode})", "FontProbe.Measure");
    }

    // Fraction of non-background pixels with intermediate coverage. Lower is crisper.
    static double Soft(FramePixels image)
    {
        int total = 0, soft = 0;
        for (int i = 0; i < image.Rgba.Length; i += 4)
        {
            int v = image.Rgba[i];
            if (v > 10) total++;
            if (v is > 32 and < 226) soft++;
        }
        return soft / (double)total;
    }

    static void CheckTransforms(FrameDevice device)
    {
        Frame2D Draw(Matrix3x2 transform) => Scenes.List(f =>
        {
            using var t = f.Transform(transform);
            f.Text("HH", new(10, 10, 44, 32), "Mono", 20, Color.White);
        });
        var plain = device.Render(Draw(Matrix3x2.Identity));
        var mirrored = device.Render(Draw(new(-1, 0, 0, 1, 160, 0)));
        for (int y = 0; y < plain.Height; y++)
        for (int x = 0; x < plain.Width; x++)
            Require(plain.Rgba[(y * 160 + x) * 4] == mirrored.Rgba[(y * 160 + 159 - x) * 4], "mirror");
        var turned = device.Render(Draw(new(0, 1, -1, 0, 96, 0)));
        for (int y = 0; y < 96; ++y)
        for (int x = 0; x < 96; ++x)
            Require(plain.Rgba[(y * 160 + x) * 4] == turned.Rgba[(x * 160 + 95 - y) * 4], "rotation");
        var skewed = device.Render(Draw(new(1, .12f, .4f, 1, 0, 0)));
        Require(Ink(skewed) > 50 && !Same(plain, skewed), "shear");

        var doubled = device.Render(Draw(Matrix3x2.Identity), 320, 192);
        var scaled = device.Render(Draw(Matrix3x2.CreateScale(2)));
        for (int y = 0; y < 96; y++)
            Require(doubled.Rgba.AsSpan(y * 320 * 4, 160 * 4).SequenceEqual(scaled.Rgba.AsSpan(y * 160 * 4, 160 * 4)),
                "world and output scale differ");
        var small = device.Render(Label("Hi"));
        device.RegisterImage("small-label", small.Width, small.Height, small.Rgba);
        var stretched = device.Render(Scenes.List(f => f.Sprite("small-label", new(0, 0, 160, 96), new(0, 0, 160, 96))), 320, 192);
        var native = device.Render(Label("Hi"), 320, 192);
        Console.WriteLine($"Text soft share native={Soft(native):F4} stretched={Soft(stretched):F4}");
        Require(Soft(native) < Soft(stretched) && Ink(native) > 2 * Ink(small), "native resolution");

        var layer = device.Render(Scenes.List(f =>
        {
            using var hardEdges = f.Group(smooth: false);
            f.Rectangle(new(0, 0, 160, 96), Color.Black);
            using var outer = f.Clip(new(30, 0, 100, 96));
            using var translate = f.Translate(10, 0);
            using var inner = f.Clip(new(0, 40, 160, 18));
            f.Text("HHHHHHHH", new(0, 0, 140, 96), "Mono", 30, Color.FromArgb(128, Color.White), pointAnchor: true);
            f.Rectangle(new(65, 0, 10, 96), Color.Blue);
        }));
        int solid = 0;
        for (int y = 0; y < 96; y++)
        for (int x = 0; x < 160; x++)
        {
            int v = layer.Rgba[4 * (y * 160 + x)];
            Require(v <= 129, "alpha");
            if (x < 30 || x >= 130 || y < 40 || y >= 58 || x is >= 75 and < 85) Require(v == 0, "overlap or clip");
            if (v >= 127) ++solid;
        }
        Require(solid > 60, "clipped text vanished");
        Console.WriteLine("Text scale, rotation, shear, reflection, nested clip, alpha and order passed");
    }

    static void Stress(FrameDevice reused)
    {
        foreach (int size in new[] { 14, 21 })
        {
            using var fresh = new FrameDevice();
            fresh.RegisterFont("Korean", Korean);
            var sample = Scenes.List(f =>
            {
                for (int row = 0; row < 50; row++)
                {
                    var s = string.Create(100, row, (span, n) =>
                    {
                        for (int i = 0; i < span.Length; i++) span[i] = (char)(0xac00 + 100 * n + i);
                    });
                    f.Text(s, new(0, row * 28, 2200, 28), "Korean", size, Color.White, align: Alignment.Near);
                }
            }, 2200, 1400);
            var first = fresh.Render(sample);
            Require(first.MissingCodePoints.Count == 0 && first.SkippedText == 0 && Ink(first) > 50000, "stress coverage");
            int before = reused.FontCache.Evictions;
            for (int i = 0; i < 3; ++i)
            {
                Require(Same(first, reused.Render(sample)), "eviction changed a pinned glyph");
                var stats = reused.FontCache;
                Require(stats.Pages <= 4 && stats.Glyphs <= 2048 && stats.Evictions > before, "atlas budget");
                before = stats.Evictions;
            }
            Console.WriteLine($"Text stress size={size} scalars=5000 frames=3 cache={reused.FontCache}");
        }
    }
}
