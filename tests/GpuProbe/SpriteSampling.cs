using Engine.Gpu;

// Test renderer for integer source/destination rectangles on the default background.
// Work in double precision and accumulate the four contributions directly over the
// background. No sampler, inverse matrix or coordinate helper is shared with the GPU.
static class SpriteSampling
{
    static readonly Color Background = Color.FromArgb(6, 10, 20);

    static Color Sample(ImageData image, Rectangle src, Rectangle dst, int x, int y,
        bool flipX, bool flipY, Color tint)
    {
        if (!dst.Contains(x, y)) return Background;
        double sx = (x - dst.Left + .5) * src.Width / dst.Width - .5;
        double sy = (y - dst.Top + .5) * src.Height / dst.Height - .5;
        if (flipX) sx = src.Width - 1 - sx;
        if (flipY) sy = src.Height - 1 - sy;
        double r = 0, g = 0, b = 0, alpha = 0;
        int left = (int)Math.Floor(sx), top = (int)Math.Floor(sy);
        for (int j = top; j <= top + 1; j++)
        for (int i = left; i <= left + 1; i++)
        {
            int u = src.Left + Math.Clamp(i, 0, src.Width - 1);
            int v = src.Top + Math.Clamp(j, 0, src.Height - 1);
            int p = (v * image.Width + u) * 4;
            double weight = (1 - Math.Abs(sx - i)) * (1 - Math.Abs(sy - j));
            double a = weight * image.Pixels[p + 3] * tint.A / (255 * 255);
            alpha += a;
            r += a * image.Pixels[p] * tint.R / 255;
            g += a * image.Pixels[p + 1] * tint.G / 255;
            b += a * image.Pixels[p + 2] * tint.B / 255;
        }
        int Over(double value, byte clear) => (int)Math.Round(value + (1 - alpha) * clear);
        return Color.FromArgb(Over(r, Background.R), Over(g, Background.G), Over(b, Background.B));
    }

    public static byte[] Reference(Scene scene, ImageData image)
    {
        var c = scene.Frame[0];
        return ImageData.Create(scene.Width, scene.Height, (x, y) =>
            Sample(image, Rectangle.Round(c.Source), Rectangle.Round(c.Box), x, y, c.FlipX, c.FlipY, c.Color)).Pixels;
    }

    static int Differences(byte[] actual, byte[] expected, int tolerance)
    {
        if (expected.Length != actual.Length) throw new InvalidDataException("Sprite output length");
        int count = 0;
        for (int i = 0; i < actual.Length; i += 4)
        for (int c = 0; c < 4; c++)
            if (Math.Abs(actual[i + c] - expected[i + c]) > tolerance) { count++; break; }
        return count;
    }

    public static void CheckScene(byte[] actual, byte[] expected)
    {
        int wrong = Differences(actual, expected, 1);
        if (wrong != 0) throw new InvalidDataException($"Bilinear scene differs from CPU at {wrong} pixels");
    }

    public static void Check(FrameDevice device)
    {
        var white = ImageData.Create(16, 16, (_, _) => Color.White);
        var atlas = ImageData.Create(32, 16, (x, _) => x < 16 ? Color.Lime : Color.Blue);
        var pattern = ImageData.Create(11, 7, (x, y) => Color.FromArgb(20 * x, 37 * y, 255 - 11 * y - x));
        var translucent = ImageData.Create(9, 7, (x, y) => (x, y) switch
        {
            (3, 2) => Color.FromArgb(0, 255, 0, 255),
            (4, 2) => Color.FromArgb(98, 10, 105, 55),
            (5, 2) => Color.Yellow,
            (3, 3) => Color.Red,
            (4, 3) => Color.FromArgb(185, 120, 50, 250),
            (5, 3) => Color.Cyan,
            _ => Color.Lime
        });
        void Add(string name, ImageData image) => device.RegisterImage(name, image.Width, image.Height, image.Pixels);
        Add("white", white);
        Add("atlas", atlas);
        Add("pattern", pattern);
        Add("translucent", translucent);

        int failed = 0;
        foreach (bool? pixelated in new bool?[] { null, false })
        {
            int cases = 0, pixels = 0;
            string mode = pixelated == null ? "null" : "false";
            void Compare(string label, FramePixels actual, Func<int, int, Color> pixel, int tolerance = 0)
            {
                byte[] expected = ImageData.Create(actual.Width, actual.Height, pixel).Pixels;
                int wrong = Differences(actual.Rgba, expected, tolerance);
                cases++;
                pixels += expected.Length / 4;
                if (wrong == 0) return;
                Console.WriteLine($"GPU sprite {mode} {label} wrong={wrong}/{expected.Length / 4}");
                failed++;
            }

            foreach (int size in new[] { 16, 32 })
            {
                var tiles = Scenes.List(f =>
                {
                    using var style = f.Group(pixelated: pixelated);
                    for (int y = 0; y < 4; y++)
                    for (int x = 0; x < 4; x++)
                        f.Sprite("white", new(0, 0, 16, 16), new(x * size, y * size, size, size));
                }, 4 * size, 4 * size);
                Compare($"tiles-{size}", device.Render(tiles), (_, _) => Color.White);
                if (size == 16)
                    Compare("fit", device.Render(tiles, 101, 109),
                        (_, y) => y is >= 4 and < 105 ? Color.White : Background);

                var cell = Scenes.List(f =>
                {
                    using var style = f.Group(pixelated: pixelated);
                    f.Sprite("atlas", new(0, 0, 16, 16), new(0, 0, size, size));
                }, size + 1, size + 1);
                Compare($"atlas-{size}", device.Render(cell), (x, y) => x < size && y < size ? Color.Lime : Background);
            }

            // No blue texel center belongs to either source, even at a fractional edge.
            foreach (var crop in new[] { new RectangleF(3.75f, 0, 12.5f, 16), new RectangleF(15.875f, 6.125f, .0625f, .125f) })
            {
                var cell = Scenes.List(f =>
                {
                    using var style = f.Group(smooth: false, pixelated: pixelated);
                    f.Sprite("atlas", crop, new(0, 0, 32, 24));
                }, 32, 24);
                Compare($"fractional-{crop.Width}", device.Render(cell), (_, _) => Color.Lime);
            }

            foreach (bool flipX in new[] { false, true })
            foreach (bool flipY in new[] { false, true })
            {
                foreach (var src in new[] { new Rectangle(0, 0, 11, 7), new Rectangle(2, 1, 7, 5) })
                {
                    var one = Scenes.List(f =>
                    {
                        using var style = f.Group(pixelated: pixelated);
                        f.Sprite("pattern", src, new(2, 3, src.Width, src.Height), flipX, flipY);
                    }, 16, 12);
                    Compare($"1x-{src.Width}-{flipX}-{flipY}", device.Render(one), (x, y) =>
                    {
                        x -= 2;
                        y -= 3;
                        if ((uint)x >= src.Width || (uint)y >= src.Height) return Background;
                        int u = flipX ? src.Right - x - 1 : src.X + x;
                        int v = flipY ? src.Bottom - y - 1 : src.Y + y;
                        int i = 4 * (v * pattern.Width + u);
                        return Color.FromArgb(pattern.Pixels[i], pattern.Pixels[i+1], pattern.Pixels[i+2]);
                    });
                }

                Rectangle crop = new(3, 2, 3, 2), dst = new(2, 1, 19, 13);
                var tint = Color.FromArgb(171, 225, 134, 195);
                var enlarged = Scenes.List(f =>
                {
                    using var style = f.Group(pixelated: pixelated);
                    f.Sprite("translucent", crop, dst, flipX, flipY, tint);
                }, 23, 16);
                Compare($"tint-{flipX}-{flipY}", device.Render(enlarged),
                    (x, y) => Sample(translucent, crop, dst, x, y, flipX, flipY, tint), 1);
            }

            var rotated = Scenes.List(f =>
            {
                using var style = f.Group(pixelated: pixelated);
                using var origin = f.Translate(23, 21);
                using var rotation = f.Rotate(27);
                f.Sprite("white", new(0, 0, 16, 16), new(-8, -6, 16, 12));
            }, 46, 42);
            var (sin, cos) = Math.SinCos(27 * Math.PI / 180);
            Compare("rotated", device.Render(rotated), (x, y) =>
            {
                double dx = x + .5 - 23, dy = y + .5 - 21;
                double u = dx * cos + dy * sin, v = dy * cos - dx * sin;
                return u >= -8 && u < 8 && v >= -6 && v < 6 ? Color.White : Background;
            });
            Console.WriteLine($"GPU sprite {mode} cases={cases} pixels={pixels}");
        }
        if (failed != 0) throw new InvalidDataException($"Sprite comparisons failed in {failed} cases");
    }
}
