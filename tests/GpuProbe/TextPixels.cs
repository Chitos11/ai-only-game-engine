using System.Numerics;
using Engine.Gpu;
using Engine.Rendering;
using SDL3;

static partial class FontProbe
{
    // The black background ends inside the possibly fractional viewport. Ignore
    // only its outside edge when locating text, then compare every RGBA byte.
    static Rectangle InkBounds(FramePixels p)
    {
        int left = p.Width, top = p.Height, right = 0, bottom = 0;
        for (int y = 2; y < p.Height - 2; y++)
        for (int x = 2; x < p.Width - 2; x++)
        {
            if (p.Rgba[4 * (y * p.Width + x)] == 0) continue;
            left = Math.Min(left, x);
            top = Math.Min(top, y);
            right = Math.Max(right, x + 1);
            bottom = Math.Max(bottom, y + 1);
        }
        Require(right > left && bottom > top, "empty text bounds");
        return Rectangle.FromLTRB(left, top, right, bottom);
    }

    static bool SameInk(FramePixels a, FramePixels b)
    {
        var x = InkBounds(a);
        var y = InkBounds(b);
        if (x.Size != y.Size || Math.Abs(x.Left - y.Left) > 1 || Math.Abs(x.Top - y.Top) > 1) return false;
        for (int row = 0; row < x.Height; row++)
            if (!a.Rgba.AsSpan(4 * ((x.Top + row) * a.Width + x.Left), 4 * x.Width)
                .SequenceEqual(b.Rgba.AsSpan(4 * ((y.Top + row) * b.Width + y.Left), 4 * y.Width))) return false;
        return true;
    }

    static void CheckPixelGrid(FrameDevice device)
    {
        var failed = new List<string>();
        void Check(string test, bool ok)
        {
            if (!ok) failed.Add(test);
        }

        Frame2D Score(float offset = 0, float scale = 1, int height = 120) => Scenes.List(f =>
        {
            f.Rectangle(new(0, 0, 480 * scale, height * scale), Color.Black);
            // A fractional canvas height leaves half the spare pixel space above the text.
            float dy = (MathF.Ceiling(height * scale) - height * scale) / 2;
            using var move = f.Translate(offset, offset + dy);
            f.Text("HELLO 점수 12345", new(0, 0, 480 * scale, 60 * scale), "Mono", 22 * scale, Color.White);
            if (height > 60)
                f.Text("다시 시작 Hill", new(0, 60 * scale, 480 * scale, 60 * scale), "Korean", 16 * scale, Color.White);
        }, (int)(480 * scale), (int)MathF.Ceiling(height * scale));

        var list = Score();
        var original = device.Render(list);
        foreach (var (width, height, d) in new[] { (480, 120, 0f), (481, 120, 0f), (480, 121, 0f),
            (481, 121, 0f), (480, 120, .25f), (480, 120, .5f) })
        {
            var frame = device.Render(Score(d), width, height);
            bool same = SameInk(original, frame);
            Console.WriteLine($"Text grid {width}x{height} offset={d} soft={Soft(frame):F4} same={same}");
            Check($"grid {width}x{height} +{d}", same);
        }

        var first = device.Render(Score(height: 60));
        foreach (float d in new[] { 0f, .25f, .5f })
        {
            var shifted = device.Render(Score(d, height: 60));
            Console.WriteLine($"Text grid 480x60 offset={d} soft={Soft(shifted):F4}");
            Check($"single line +{d}", SameInk(first, shifted));
        }

        // A real 1x SDL_ttf mask is independent of the GPU layout code, so
        // resampling both the scaled and the 1x frame cannot make this pass.
        foreach (float scale in new[] { 1.25f, 1.6875f })
        {
            var large = device.Render(list, (int)(480 * scale), (int)MathF.Ceiling(120 * scale));
            var direct = device.Render(Score(scale: scale));
            var glyph = Scenes.List(f =>
            {
                f.Rectangle(new(0, 0, 160, 96), Color.Black);
                f.Text("H", new(0, 0, 160, 96), "Mono", 22, Color.White);
            });
            var mask = device.Render(glyph, (int)(160 * scale), (int)(96 * scale));
            double expected = NativeSoft(22 * scale);
            Console.WriteLine($"Text grid scale={scale} soft={Soft(large):F4} direct={Soft(direct):F4} H={Soft(mask):F4} native={expected:F4}");
            Check($"1x score {scale}", SameInk(large, direct));
            Check($"native H {scale}", Math.Abs(Soft(mask) - expected) < .0001);
            int width = InkBounds(large).Width, originalWidth = InkBounds(original).Width;
            Console.WriteLine($"Text grid width scale={scale} original={originalWidth} output={width}");
            Check($"line width {scale}", Math.Abs(width / scale - originalWidth) < 8);

            FramePixels Shorten(string value) => device.Render(Scenes.List(f =>
                f.Text(value, new(16, 0, 127, 96), "Mono", 30, Color.White)), (int)(160 * scale), (int)(96 * scale));
            var shortened = Shorten("HHHHHHHHHHHH");
            var explicitEnd = Shorten("HHHHH…");
            Check($"ellipsis {scale}", shortened.TruncatedLines == 1 && explicitEnd.TruncatedLines == 0 &&
                Same(shortened, explicitEnd));
        }

        FramePixels Transform(Matrix3x2 transform) => device.Render(Scenes.List(f =>
        {
            f.Rectangle(new(0, 0, 160, 96), Color.Black);
            using var world = f.Transform(transform);
            f.Text("H", new(10, 10, 50, 50), "Mono", 22, Color.White);
        }));
        var wide = Transform(Matrix3x2.CreateScale(1.5f, 1));
        Check("independent scale", Math.Abs(Soft(wide) - NativeSoft(22, 108)) < .0001);
        foreach (var axis in new[] { new Matrix3x2(-1, 0, 0, 1, 160, 0), new(1, 0, 0, -1, 0, 96),
            new(0, 1, -1, 0, 96, 0) })
        {
            var turned = Transform(axis);
            var shifted = Transform(axis * Matrix3x2.CreateTranslation(.5f, .25f));
            Check("shifted axis", SameInk(turned, shifted) && Math.Abs(Soft(turned) - NativeSoft(22)) < .0001);
        }

        try { CheckOversize(device); }
        catch (ArgumentOutOfRangeException e) { failed.Add(e.Message); }
        Require(failed.Count == 0, "pixel grid: " + string.Join(", ", failed));
    }

    static double NativeSoft(float size, int horizontalDpi = 72)
    {
        nint font = TTF.OpenFont(Path.Combine("artifacts", "fonts", "DejaVuSansMono.ttf"), size);
        Require(font != 0, "reference font");
        nint image = 0;
        try
        {
            Require(TTF.SetFontSizeDPI(font, size, horizontalDpi, 72), "reference DPI");
            Require(TTF.GetGlyphMetrics(font, 'H', out int l, out int r, out int bottom, out int top, out _),
                "reference metrics");
            image = TTF.GetGlyphImage(font, 'H', out TTF.ImageType _);
            Require(image != 0, "reference mask");
            int soft = 0, total = 0;
            for (int y = 0; y < top - bottom; y++)
            for (int x = 0; x < r - l; x++)
            {
                Require(SDL.ReadSurfacePixel(image, x, y, out _, out _, out _, out byte a), "reference alpha");
                if (a > 10) total++;
                if (a is > 32 and < 226) soft++;
            }
            return soft / (double)total;
        }
        finally
        {
            if (image != 0) SDL.DestroySurface(image);
            TTF.CloseFont(font);
        }
    }

    static void CheckOversize(FrameDevice device)
    {
        Rectangle Zoom(float scale) => InkBounds(device.Render(Scenes.List(f =>
        {
            f.Rectangle(new(0, 0, 1440, 1440), Color.Black);
            using var center = f.Translate(720, 720);
            using var zoom = f.Transform(Matrix3x2.CreateScale(scale));
            f.Text("H", new(-12, -12, 24, 24), "Mono", 20, Color.White);
        }, 1440, 1440)));
        var atLimit = Zoom(1024f / 20);
        var enlarged = Zoom(60);
        const float factor = 1200f / 1024;
        foreach (var (a, b) in new[] { (atLimit.Left, enlarged.Left), (atLimit.Right, enlarged.Right),
            (atLimit.Top, enlarged.Top), (atLimit.Bottom, enlarged.Bottom) })
            Require(Math.Abs((a - 720) * factor - (b - 720)) <= 2, "oversize glyph position or scale");

        FramePixels Outside(bool add) => device.Render(Scenes.List(f =>
        {
            if (add)
            {
                using var scale = f.Transform(Matrix3x2.CreateScale(10000));
                f.Text("H", new(100, 100, 60, 60), "Mono", 20, Color.White);
            }
            f.Text("OK", new(0, 0, 160, 96), "Mono", 20, Color.White);
        }));
        var visible = Outside(true);
        Require(Ink(visible) > 50 && Same(visible, Outside(false)), "oversize offscreen glyph");
        Console.WriteLine($"Text oversize 1024={atLimit} 1200={enlarged} offscreen passed");
    }
}
