using Engine.Gpu;
using Engine.Rendering;

static partial class FontProbe
{
    static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException("Text: " + message);
    }

    static void Throws<T>(Action action, string word) where T : Exception
    {
        try { action(); }
        catch (T ex) when (ex.Message.Contains(word, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new InvalidDataException("Text: expected " + typeof(T).Name + " for " + word);
    }

    static byte[] Font(string name) => File.ReadAllBytes(Path.Combine("artifacts", "fonts", name + ".ttf"));
    // The artifact comparison process needs only pixels, not the font files.
    static class Files
    {
        internal static readonly byte[] Latin = Font("DejaVuSans"), Korean = Font("NanumGothic-Regular"),
            Bold = Font("DejaVuSans-Bold"), Mono = Font("DejaVuSansMono");
    }

    static byte[] Latin => Files.Latin;
    static byte[] Korean => Files.Korean;
    static byte[] Bold => Files.Bold;
    static byte[] Mono => Files.Mono;

    static Frame2D Label(string value, string name = "Latin", bool bold = false) =>
        Scenes.List(f => f.Text(value, new(0, 0, 160, 96), name, 30, Color.White, bold));
    static bool Same(FramePixels a, FramePixels b) => a.Rgba.AsSpan().SequenceEqual(b.Rgba);
    static int Ink(FramePixels p) => p.Rgba.Where((_, i) => i % 4 == 0).Count(v => v > 60);

    static void StarterFonts()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            root.CreateSubdirectory("data/fonts");
            File.Copy("templates/starter/data/fonts.json", Path.Combine(root.FullName, "data/fonts.json"));
            const string font = "assets/fonts/NotoSansKR-Regular.otf";
            File.Copy(font, Path.Combine(root.FullName, "data/fonts/NotoSansKR-Regular.otf"));
            using var device = new FrameDevice();
            long start = GC.GetAllocatedBytesForCurrentThread();
            Offscreen.RegisterFonts(device, root.FullName);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            Console.WriteLine($"starter font registration allocated {bytes} bytes");
            Require(bytes < 2 * new FileInfo(font).Length, "duplicated starter font data");
            var title = device.Render(Label("한글", "Segoe UI", true));
            var normal = device.Render(Label("한글", "Consolas"));
            Require(title.SyntheticBoldFonts.SequenceEqual(["Segoe UI"]) && Ink(normal) > 0 &&
                !Same(title, normal) && Same(normal, device.Render(Label("한글", "Malgun Gothic"))),
                "font aliases must keep independent style and family names");
        }
        finally { root.Delete(true); }
    }

    public static void Check()
    {
        StarterFonts();
        using var device = new FrameDevice();
        var empty = device.Render(Label("A"));
        Require(empty.SkippedText == 1 && empty.MissingFonts.SequenceEqual(["Latin"]) && Ink(empty) == 0,
            "no fonts");
        Throws<ArgumentException>(() => device.RegisterFont("bad", [1, 2, 3]), "font");
        var bytes = (byte[])Latin.Clone();
        device.RegisterFont("Latin", bytes);
        Array.Clear(bytes);
        Throws<ArgumentException>(() => device.RegisterFont("Latin", Latin), "Latin");
        Throws<ArgumentException>(() => device.AddFallbackFont("unknown"), "unknown");
        var regular = device.Render(Label("ABC"));
        var synthetic = device.Render(Label("ABC", bold: true));
        Require(Ink(regular) > 100 && Ink(synthetic) > Ink(regular) &&
            synthetic.SyntheticBoldFonts.SequenceEqual(["Latin"]), "synthetic bold");
        device.RegisterFont("Latin", Bold, bold: true);
        var bold = device.Render(Label("ABC", bold: true));
        Require(bold.SyntheticBoldFonts.Count == 0 && !Same(synthetic, bold), "registered bold");
        var missing = device.Render(Label("\U0010ffff"));
        Require(missing.MissingCodePoints.SequenceEqual([0x10ffff]) && Ink(missing) > 20 &&
            missing.SkippedText == 0 && Ink(missing) < 400, "visible missing character");
        Require(device.Render(Label("abc", "unknown")).SkippedText == 1, "unregistered without fallback");
        device.RegisterFont("Korean", Korean);
        device.AddFallbackFont("Korean");
        device.AddFallbackFont("Latin");
        var fallback = device.Render(Label("한글", "unknown"));
        Require(fallback.MissingFonts.SequenceEqual(["unknown"]) && fallback.Fallbacks.Count == 2 &&
            fallback.Fallbacks.All(x => x.Font == "Korean") && fallback.SkippedText == 0, "fallback order");
        var composed = device.Render(Label("한글", "Korean"));
        Require(Same(fallback, composed) && Ink(composed) > 200 && composed.MissingCodePoints.Count == 0 &&
            Same(composed, device.Render(Label("\u1112\u1161\u11ab\u1100\u1173\u11af", "Korean"))), "Hangul NFC");
        var mixed = device.Render(Label("한✉", "Korean"));
        Require(mixed.Fallbacks.Count == 1 && mixed.Fallbacks[0].CodePoint == 0x2709 &&
            mixed.Fallbacks[0].Font == "Latin" && mixed.MissingFonts.Count == 0, "symbol fallback");
        foreach (string value in new[] { "", "\ud800X\udc00", "مرحبا", "🙂", new string('a', 1000) })
            Require(device.Render(Label(value)).SkippedText == 0, "safe Unicode");
        var longLine = device.Render(Scenes.List(f => f.Text(new string('a', 1000), new(0, 0, 160, 96),
            "Latin", 20, Color.White, pointAnchor: true)));
        Require(longLine.SkippedText == 0 && longLine.TruncatedLines == 0 && Ink(longLine) > 50,
            "untrimmed thousand-character label");
        Require(empty.MissingFonts.Count == 1 && fallback.Fallbacks.Count == 2 &&
            missing.MissingCodePoints.Count == 1, "result lifetime");
        device.Dispose();
        Throws<ObjectDisposedException>(() => device.RegisterFont("more", Korean), "FrameDevice");
        Throws<ObjectDisposedException>(() => device.AddFallbackFont("Latin"), "FrameDevice");
        Console.WriteLine("Text font selection, NFC, diagnostics and lifetime passed");
    }
}
