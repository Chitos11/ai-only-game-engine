using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;

internal static class UiTextProbe
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("UI text: " + message);
    }

    public static void Compare(string root)
    {
        string[] Read(string os) => File.ReadAllLines(Path.Combine(root, os + "-traces", "ui-lines.jsonl"));
        var linux = Read("linux");
        Require(linux.Length == 200 && linux.SequenceEqual(Read("windows")), "platform line breaks differ");
        Console.WriteLine("200 wrapped UI labels matched across Linux and Windows");
    }

    public static void Record(string output)
    {
        Directory.CreateDirectory(output);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(root.FullName, "data", "fonts"));
            File.Copy("templates/starter/data/fonts.json", Path.Combine(root.FullName, "data", "fonts.json"));
            const string name = "NotoSansKR-Regular.otf";
            File.Copy(Path.Combine("assets", "fonts", name), Path.Combine(root.FullName, "data", "fonts", name));
            using var book = Offscreen.OpenFonts(root.FullName);
            using var device = new FrameDevice();
            Offscreen.RegisterFonts(device, root.FullName);

            EnlargedLabels(book, device);
            var random = new Random(4302);
            UiLayout Label(bool wrap, int i)
            {
                string font = i % 4 == 0 ? "Unknown" : "Segoe UI";
                var layout = UiLayout.Parse($$$"""
                    {"format":1,"root":{"kind":"text","name":"title","align":"start",
                    "font":"{{{font}}}","fontSize":{{{12 + i % 9}}},"bold":{{{(i % 2 == 0 ? "true" : "false")}}},
                    "wrap":{{{(wrap ? "true" : "false")}}}}}
                    """);
                layout.OpenFonts = () => book;
                return layout;
            }
            var frame = new Frame2D();
            FramePixels Draw(UiLayout ui, int w, int h)
            {
                frame.Begin(w, h);
                frame.Rectangle(new(0, 0, w, h), Color.Black);
                ui.Draw(frame);
                frame.End();
                return device.Render(frame);
            }

            const string letters = "가나다라마바사한글영어日本漢字かなカナTextQuery0123456789";
            string Sample() => new(Enumerable.Range(0, random.Next(6, 14))
                .Select(_ => letters[random.Next(letters.Length)]).ToArray());
            int worst = 0, clipped = 0, fallback = 0;
            for (int i = 0; i < 500; i++)
            {
                var ui = Label(false, i);
                var title = ui["title"];
                ui.Set("title", Sample());
                ui.Arrange(new(320, 40));
                var full = ui.Measure(title)!;
                var pixels = Draw(ui, 320, 40);
                Require(pixels.TruncatedLines == 0 && pixels.MissingCodePoints.Count == 0 &&
                    full.MissingFonts.SequenceEqual(pixels.MissingFonts), $"full line {i}");
                if (pixels.Fallbacks.Count > 0) fallback++;
                int left = 320, right = 0;
                for (int p = 0; p < 320 * 40; ++p)
                {
                    if (pixels.Rgba[4 * p] < 32) continue;
                    left = Math.Min(left, p % 320);
                    right = Math.Max(right, p % 320 + 1);
                }
                int delta = Math.Abs((int)full.RequiredWidth - (right - left));
                worst = Math.Max(worst, delta);
                // Required width reserves 1/3 em. The ink excludes side bearings
                // and two independently rounded antialiased edges.
                Require(right > left && delta <= Math.Ceiling(title.FontSize!.Value * .8) + 2,
                    $"ink {i} {title.Text} {right - left} vs {full.RequiredWidth}");
                int width = (int)full.RequiredWidth + (i % 3 == 0 ? -1 : i % 3 == 1 ? 0 : random.Next(-8, 9));
                ui.Arrange(new(width, 40));
                var measured = ui.Measure(title)!;
                var actual = Draw(ui, width, 40);
                Require(measured.OverflowX == Math.Max(0, full.RequiredWidth - width) &&
                    actual.TruncatedLines == (measured.OverflowX > 0 ? 1 : 0), $"ellipsis {i}");
                clipped += actual.TruncatedLines;
            }
            Require(clipped is > 100 and < 400 && fallback == 125, "control cases");
            Console.WriteLine($"UI text 500 ellipses matched, {clipped} clipped, {fallback} fallback, max ink delta {worst}px");

            Vector2[] scales = [new(.5f), new(1), new(1.25f), new(1.5f), new(2), new(3), new(1.25f, 2)];
            var records = new List<string>();
            for (int batch = 0; batch < 20; batch++)
            {
                var labels = new UiLayout[10];
                for (int i = 0; i < labels.Length; i++)
                {
                    var ui = labels[i] = Label(true, batch * 10 + i);
                    ui.Set("title", Sample() + " " + Sample());
                    ui.Arrange(new(128, 176));
                    var measured = ui.Measure(ui["title"])!;
                    Require(measured.OverflowX == 0 && measured.OverflowY == 0, "wrap overflow");
                    records.Add(JsonSerializer.Serialize(measured.Lines));
                }
                foreach (var scale in scales)
                {
                    frame.Begin((int)(128 * scale.X), (int)(176 * labels.Length * scale.Y));
                    using (frame.Transform(Matrix3x2.CreateScale(scale)))
                    {
                        for (int i = 0; i < labels.Length; i++)
                        {
                            using var offset = frame.Translate(0, i * 176);
                            var ui = labels[i];
                            ui.Draw(frame);
                            string value = frame[frame.Count - 1].Text!.Value;
                            Require(value == string.Join('\n', ui.Measure(ui["title"])!.Lines), $"line breaks {scale}");
                        }
                    }
                    frame.End();
                    var pixels = device.Render(frame);
                    Require(pixels.TruncatedLines == 0 && pixels.SkippedText == 0 &&
                        pixels.Rgba.Any(b => b != 0), $"scaled {scale}");
                }
            }
            File.WriteAllLines(Path.Combine(output, "..", "ui-lines.jsonl"), records);
            Console.WriteLine("200 wrapped UI labels x 7 scales without truncation");

            var probe = Label(true, 3);
            var label = probe["title"];
            probe.Set("title", "\u1112\u1161\u11ab\u1100\u1173\u11af");
            probe.Arrange(new(128, 50));
            Require(probe.Measure(label)!.Lines.Single() == "한글", "jamo");
            probe.Set("title", "\ud800\U0010FFFF");
            var invalid = probe.Measure(label)!;
            Require(invalid.Lines[0].StartsWith('\ufffd') && invalid.MissingCodePoints.Contains("U+10FFFF"), "invalid scalar");
            Costs(book);
        }
        finally { root.Delete(true); }
    }

    static void EnlargedLabels(FrameDevice.FontBook book, FrameDevice device)
    {
        var frame = new Frame2D();
        frame.Begin(800, 450);
        string[] styles = ["", ""","fontSize":20""", ""","wrap":true"""];
        for (int i = 0; i < styles.Length; i++)
        {
            var label = UiLayout.Parse($$$"""
                {"format":1,"root":{"kind":"text","name":"title"{{{styles[i]}}}}}
                """);
            label.OpenFonts = () => book;
            label.Set("title", "Sharp edges 0123456789 한글 日本語");
            label.Arrange(new(800, 31));
            using var offset = frame.Translate(0, 50 * i);
            label.Draw(frame);
        }
        frame.End();
        var pixels = device.Render(frame, 1920, 1080);
        Require(pixels.TruncatedLines == 0 && pixels.MissingCodePoints.Count == 0, "sharpness sample");

        // Sample the clear color so antialiased rectangle borders do not count as ink.
        byte background = pixels.Rgba[0];
        // Each 50-unit band covers 120 output rows. Filtering a stretched mask
        // increases the fraction of white ink pixels with partial coverage.
        double EdgeFraction(int band)
        {
            int ink = 0, edges = 0;
            int stride = 120 * pixels.Width * 4;
            for (int p = band * stride; p < (band + 1) * stride; p += 4)
            {
                if (pixels.Rgba[p] == background) continue;
                ink++;
                if (pixels.Rgba[p] < 255) edges++;
            }
            Require(ink > 1000, $"empty sharpness sample {band}");
            return (double)edges / ink;
        }
        double plain = EdgeFraction(0), sized = EdgeFraction(1), wrapped = EdgeFraction(2);
        Console.WriteLine($"UI edges at 2.4x: default {plain:F4}, fontSize {sized:F4}, wrap {wrapped:F4}");

        var children = Enumerable.Range(0, 60).Select(i => new
        {
            name = $"label{i}", kind = i % 2 == 0 ? "text" : "button",
            x = 160 * (i % 5), y = 37 * (i / 5), width = 160, height = 31
        });
        var ui = UiLayout.Parse(JsonSerializer.Serialize(new { format = 1, root = new { kind = "box", name = "grid", children } }));
        ui.OpenFonts = () => book;
        string[] words = ["Gold", "한글", "日本語", "Item", "Abcde", "버튼", "WWW", "Query"];
        for (int i = 0; i < 60; i++) ui.Set($"label{i}", words[i % words.Length] + i);
        ui.Arrange(new(800, 450));
        foreach (var item in ui.TextElements())
            item.Width = new((int)ui.Measure(item)!.RequiredWidth, null);
        ui.Arrange(new(800, 450));
        Require(ui.TextElements().Count(item => ui.Measure(item) is { Fits: true } m &&
            m.RequiredWidth == item.Bounds.Width) == 60, "60 exact fits");

        frame.Begin(800, 450);
        ui.Draw(frame);
        frame.End();
        int clipped = 0;
        (int W, int H)[] sizes = [(800, 450), (1000, 563), (1280, 720), (1920, 1080), (2560, 1440)];
        foreach (var (w, h) in sizes)
        {
            var grid = device.Render(frame, w, h);
            Require(grid.SkippedText == 0 && grid.MissingCodePoints.Count == 0, "default grid");
            Console.WriteLine($"UI default 60 labels at {w}x{h}: {grid.TruncatedLines} truncated");
            clipped += grid.TruncatedLines;
        }

        // Direct game text retains output-size ellipses. For generous boxes and
        // boxes overflowing at both resolutions, UI text must match it byte for byte.
        frame.Begin(800, 450);
        foreach (var item in ui.TextElements())
            frame.Text(item.Text, item.Bounds, "Segoe UI", 20, Color.White, item.Kind == "button");
        frame.End();
        Require(device.Render(frame, 1920, 1080).TruncatedLines > 0, "direct text changed");

        FramePixels Control(int width, bool direct)
        {
            var label = UiLayout.Parse("""{"format":1,"root":{"kind":"text","name":"title"}}""");
            label.Set("title", "한글 Game 123");
            label.Arrange(new(width, 31));
            frame.Begin(200, 40);
            if (direct) frame.Text(label["title"].Text, label["title"].Bounds, "Segoe UI", 20, Color.White);
            else label.Draw(frame);
            frame.End();
            return device.Render(frame, 480, 96);
        }
        foreach (int width in new[] { 65, 200 })
        {
            var direct = Control(width, true);
            var caption = Control(width, false);
            Require(direct.TruncatedLines == (width == 65 ? 1 : 0) &&
                direct.TruncatedLines == caption.TruncatedLines &&
                direct.Rgba.AsSpan().SequenceEqual(caption.Rgba), $"default label pixels {width}");
        }
        Require(Math.Abs(sized - plain) < .05 && Math.Abs(wrapped - plain) < .05, "blurred UI text");
        Require(clipped == 0, "exact-fit default labels truncated");
    }

    static void Costs(FrameDevice.FontBook book)
    {
        var stopwatch = Stopwatch.StartNew();
        var list = UiLayout.Parse("""
            {"format":1,"root":{"kind":"list","axis":"vertical","name":"stock","itemSize":35,
              "item":{"kind":"text","name":"item","fontSize":16,"wrap":true}}}
            """);
        list.OpenFonts = () => book;
        list.BindList("stock", new UiKeys(Enumerable.Range(1, 10000).Select(i => $"k{i}")),
            r => r.Set("item", "준비 완료 " + r.Key));
        list.Arrange(new(220, 210));
        stopwatch.Restart();
        int count = list.TextElements().Count(item => list.Measure(item)!.Fits);
        Require(count == 10000, "scan");
        Console.WriteLine($"UI text 10000 rows {stopwatch.Elapsed.TotalMilliseconds:F2} ms");

        long delta = 0;
        AllocationCheck.Zero(() =>
        {
            var layout = UiLayout.Parse("""
                {"format":1,"root":{"kind":"button","name":"clock","fontSize":16,"wrap":true}}
                """);
            layout.OpenFonts = () => book;
            var frame = new Frame2D();
            void Tick(string text)
            {
                layout.Set("clock", text);
                layout.Arrange(new(120, 80));
                frame.Begin(120, 80);
                layout.Draw(frame);
                frame.End();
            }
            for (int i = 0; i < 100; i++) Tick("측정 test 1000");
            long start = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 5000; i++) Tick("측정 test 1000");
            long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
            long before = GC.GetTotalMemory(true);
            for (int i = 0; i < 5000; i++) Tick($"측정 test {i}");
            delta = GC.GetTotalMemory(true) - before;
            GC.KeepAlive(layout);
            return allocated;
        }, Console.WriteLine);
        Console.WriteLine($"UI text 5000 unchanged ticks 0 bytes, 5000 changes managed delta {delta} bytes");
    }
}
