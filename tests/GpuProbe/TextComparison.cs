using System.Buffers.Binary;

// Text is white on the same dark background in both renderers. Use coverage, not
// the count of changed bytes, and compare the ink bounds independently of the box.
static partial class FontProbe
{
    readonly record struct InkBox(int Left, int Top, int Right, int Bottom, double Area)
    {
        public int Width => Right - Left;
        public override string ToString() => $"{Left},{Top},{Right},{Bottom}/{Width}/{Area:F1}";

        public bool Matches(InkBox other)
        {
            if (Area == 0 || other.Area == 0) return Area == other.Area;
            return Math.Abs(Left - other.Left) <= 2 && Math.Abs(Right - other.Right) <= 2 &&
                Math.Abs(Top - other.Top) <= 2 && Math.Abs(Bottom - other.Bottom) <= 2 &&
                Math.Abs(Width - other.Width) <= 3 &&
                Math.Abs(Area - other.Area) <= Math.Max(3, Area * .30);
        }
    }

    static InkBox Bounds(byte[] rgba, int x0 = 0, int x1 = 360, int y0 = 0, int y1 = 120)
    {
        int l = 360, t = 120, r = 0, b = 0, sum = 0;
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int red = rgba[4 * (y * 360 + x)];
            sum += Math.Max(0, red - 6);
            if (red <= 32) continue;
            l = Math.Min(l, x);
            t = Math.Min(t, y);
            r = Math.Max(r, x + 1);
            b = Math.Max(b, y + 1);
        }
        return r == 0 ? default : new(l, t, r, b, sum / 249.0);
    }

    // The ellipsis fixture uses separated H glyphs. Count tall columns grouped
    // into letters, independently of either layout engine's character advances.
    static int Retained(byte[] rgba)
    {
        int n = 0;
        bool ink = false;
        for (int x = 0; x < 360; x++)
        {
            var column = Bounds(rgba, x, x + 1);
            if (column.Area > 0 && !ink && column.Bottom - column.Top > 10) n++;
            ink = column.Area > 0;
        }
        return n;
    }

    // Hinting changes the side bearings. Move the estimated cell boundary into
    // the closest clear column so a stroke never counts toward the next glyph.
    static InkBox Cell(byte[] image, int top, int bottom, int index, int count)
    {
        var row = Bounds(image, 0, 360, top, bottom);
        int Split(int i)
        {
            if (i == 0) return 0;
            if (i == count) return 360;
            int center = row.Left + (row.Width * i + count / 2) / count;
            for (int offset = 0; offset <= row.Width / count / 4; ++offset)
            {
                int left = center - offset, right = center + offset;
                if (Bounds(image, left, left + 1, top, bottom).Area == 0) return left;
                if (Bounds(image, right, right + 1, top, bottom).Area == 0) return right;
            }
            return center;
        }
        return Bounds(image, Split(index), Split(index + 1), top, bottom);
    }

    static bool CompareInk(Scene scene, byte[] reference, byte[] candidate, string label)
    {
        var a = Bounds(reference);
        var b = Bounds(candidate);
        bool ok = a.Matches(b);
        if (scene.Name == "text-order")
        {
            // Neither the clip exterior nor the rectangle painted last may show text.
            ok &= Bounds(reference, 87, 115).Area == 0 && Bounds(candidate, 87, 115).Area == 0 &&
                Bounds(reference, 0, 45).Area == 0 && Bounds(candidate, 0, 45).Area == 0;
        }
        if (scene.Name == "text-ellipsis")
        {
            int expected = Retained(reference), actual = Retained(candidate);
            Console.WriteLine($"Text retained {label} GDI={expected} GPU={actual}");
            ok &= expected == actual && actual is > 0 and < 12;
        }
        // Monospaced tests, repeated H and the two full-width Hangul characters
        // have equal advances. Split at the gaps between cells, including spaces.
        // The occlusion fixture deliberately hides portions of multiple glyphs.
        if (scene.Name != "text-order" && a.Area > 0)
        {
            string[] rows = scene.Frame[0].Text!.Value.Split('\n');
            for (int row = 0; row < rows.Length; row++)
            {
                int top = 120 * row / rows.Length, bottom = 120 * (row + 1) / rows.Length;
                int cells = scene.Name == "text-ellipsis" ? Retained(reference) + 1 : rows[row].Length;
                for (int i = 0; i < cells; ++i)
                {
                    var expected = Cell(reference, top, bottom, i, cells);
                    var actual = Cell(candidate, top, bottom, i, cells);
                    if (expected.Matches(actual)) continue;
                    Console.WriteLine($"Text glyph mismatch {label} {scene.Name} row={row} cell={i} GDI={expected} GPU={actual}");
                    ok = false;
                }
            }
        }
        Console.WriteLine($"Text ink {label} {scene.Name} GDI={a} GPU={b} matches={ok}");
        return ok;
    }

    public static void Compare(string root)
    {
        var failed = new List<string>();
        string output = Path.Combine(root, "gpu-diff");
        foreach (var scene in Cases().Concat(Samples()))
        {
            byte[] Load(string os, string source)
            {
                var bytes = File.ReadAllBytes(Path.Combine(root, os + "-traces", "gpu", $"{scene.Name}-{source}.rgba"));
                Require(bytes.Length == 8 + 4 * scene.Width * scene.Height &&
                    BinaryPrimitives.ReadInt32LittleEndian(bytes) == scene.Width &&
                    BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)) == scene.Height, "invalid " + scene.Name);
                return bytes[8..];
            }
            void Save(string name, byte[] data) => Png.Save(Path.Combine(output, $"{scene.Name}-{name}.png"), scene, data);
            var windows = Load("windows", "gpu");
            var linux = Load("linux", "gpu");
            Save("windows", windows);
            Save("linux", linux);
            bool sample = scene.Width != 360;
            if (!sample)
            {
                var gdi = Load("windows", "gdi");
                Save("gdi", gdi);
                foreach (string os in new[] { "windows", "linux" })
                {
                    if (!CompareInk(scene, gdi, os == "windows" ? windows : linux, os))
                        failed.Add(scene.Name + "-" + os);
                    if (scene.Name != "text-order") continue;
                    foreach (var fault in Defects)
                        if (CompareInk(scene, gdi, Load(os, fault), os + "-" + fault))
                            failed.Add("undetected-" + fault + "-" + os);
                }
            }

            long error = 0;
            int max = 0, different = 0;
            for (int i = 0; i < windows.Length; i += 4)
            {
                int delta = 0;
                for (int j = 0; j < 4; ++j)
                    delta = Math.Max(delta, Math.Abs(windows[i+j] - linux[i+j]));
                max = Math.Max(max, delta);
                if (delta != 0) different++;
                error += delta;
            }
            double mean = error / (double)(scene.Width * scene.Height);
            Console.WriteLine($"Text cross {scene.Name} mean={mean:F5} max={max} different={different}");
            // Full game frames include the independently tested gradients and polygons.
            if (sample ? mean > .25 : max > 2 || mean > .05) failed.Add("cross-" + scene.Name);
        }
        Require(failed.Count == 0, "comparison failed for " + string.Join(", ", failed));
    }
}
