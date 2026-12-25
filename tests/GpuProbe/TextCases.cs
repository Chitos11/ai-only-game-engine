using Engine.Gpu;
using Engine.Rendering;

static partial class FontProbe
{
    static IEnumerable<Scene> Cases()
    {
        Scene Example(string name, string value, string face, Alignment align = Alignment.Center,
            bool bold = false, bool point = false, int width = 320) =>
            new("text-" + name, Scenes.List(f =>
            {
                var box = new RectangleF((360 - width) / 2, 6, width, 108);
                f.Text(value, box, face, 30, Color.White, bold, align, point);
            }, 360, 120), 360, 120);
        yield return Example("near", "HELLO", "Mono", Alignment.Near);
        foreach (var (id, delta) in new[] { ("quarter", .25f), ("half", .5f) })
        {
            yield return new("text-" + id, Scenes.List(f =>
            {
                using var move = f.Translate(delta, delta);
                f.Text("HELLO", new(20, 6, 320, 108), "Mono", 30, Color.White, align: Alignment.Near);
            }, 360, 120), 360, 120);
        }
        yield return Example("center", "12345", "Mono");
        yield return Example("far", "한글", "Korean", Alignment.Far);
        yield return Example("symbols", "✉ →", "Mono");
        yield return Example("bold", "HHH", "Latin", bold: true);
        yield return Example("point", "ANCHOR", "Mono", point: true, width: 4);
        yield return Example("ellipsis", "HHHHHHHHHHHH", "Mono", width: 127);
        yield return Example("newline", "HI\n42", "Mono");
        yield return Example("empty", "", "Mono");
        yield return FaultScene("normal");
    }

    static readonly string[] Defects = ["move", "align", "drop", "size", "order", "clip"];

    static Scene FaultScene(string problem) => new("text-order", Scenes.List(f =>
    {
        using var smooth = f.Group(smooth: false);
        void Cover() => f.Rectangle(new(87, 0, 28, 120), Color.FromArgb(6, 10, 20));
        if (problem == "order") Cover();
        using (f.Clip(problem == "clip" ? new(0, 0, 360, 120) : new RectangleF(45, 0, 300, 120)))
            f.Text(problem == "drop" ? "HHHHHHH" : "HHHHHHHH", new(problem == "move" ? 23 : 20, 6, 320, 108),
                "Mono", problem == "size" ? 33 : 30, Color.White,
                align: problem == "align" ? Alignment.Far : Alignment.Near);
        if (problem != "order") Cover();
    }, 360, 120), 360, 120);

    static void RecordCases(FrameDevice device, string output, Dictionary<string, ImageData> images)
    {
#if WINDOWS
        using var collection = new System.Drawing.Text.PrivateFontCollection();
        // Expose only the requested face of each family to GDI+. Otherwise it can
        // synthesize bold from the regular file instead of opening the bold file.
        foreach (string file in new[] { "DejaVuSansMono", "DejaVuSans-Bold", "NanumGothic-Regular" })
            collection.AddFontFile(Path.GetFullPath(Path.Combine("artifacts", "fonts", file + ".ttf")));
        var families = collection.Families;
        using var mono = new Font(families.Single(x => x.Name == "DejaVu Sans Mono"), 30, GraphicsUnit.Pixel);
        using var bold = new Font(families.Single(x => x.Name == "DejaVu Sans"), 30, FontStyle.Bold, GraphicsUnit.Pixel);
        using var korean = new Font(families.Single(x => x.Name is "NanumGothic" or "나눔고딕" or "Nanum Gothic"), 30, GraphicsUnit.Pixel);
        Require(bold.Bold && bold.Name == "DejaVu Sans", "private bold family");
        Font Resolve(Lettering t) => t.Font switch { "Mono" => mono, "Korean" => korean, _ => bold };
        foreach (var family in families) family.Dispose();
#endif
        foreach (var scene in Cases())
        {
            var frame = device.Render(scene.Frame);
            Require(frame.SkippedText == 0 && frame.Fallbacks.Count == 0 && frame.MissingCodePoints.Count == 0,
                scene.Name + " has missing characters");
            Require((Ink(frame) == 0) == (scene.Name == "text-empty"), scene.Name + " ink");
            Require(frame.TruncatedLines == (scene.Name == "text-ellipsis" ? 1 : 0), scene.Name + " truncation");
            Comparison.Record(output, scene, "gpu", frame.Rgba);
#if WINDOWS
            Comparison.Record(output, scene, "gdi", Reference.Draw(scene.Frame, scene.Width, scene.Height, images, Resolve));
#endif
        }
        foreach (var defect in Defects)
        {
            var bad = FaultScene(defect);
            Comparison.Record(output, bad, defect, device.Render(bad.Frame).Rgba);
        }
    }
}
