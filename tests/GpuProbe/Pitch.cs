using Engine.Gpu;

static class Pitch
{
    public static void Check(FrameDevice device)
    {
        // Every texel identifies its original row and column, including the four corners.
        var image = ImageData.Create(7, 5, (x, y) => Color.FromArgb(20 + 30 * x, 40 + 45 * y, 220 - x - y));
        device.RegisterImage("odd", 7, 5, image.Pixels);
        foreach (bool flipX in new[] { false, true })
        foreach (bool flipY in new[] { false, true })
        {
            var frame = Scenes.List(f =>
            {
                using var style = f.Group(pixelated: true);
                f.Sprite("odd", new(0, 0, 7, 5), new(0, 0, 320, 192), flipX, flipY);
            }, 320, 192);

            var result = device.Render(frame, 319, 197);
            if (result.Width != 319 || result.Height != 197 || result.Rgba.Length != 319 * 197 * 4)
                throw new InvalidDataException("Unexpected readback size");
            ReadOnlySpan<byte> bars = [6, 10, 20, 255];
            const double scale = 319d / 320;
            const double top = (197 - 192 * scale) / 2;
            for (int y = 0; y < 197; y++)
            for (int x = 0; x < 319; x++)
            {
                int u = (int)((x + .5) * 7 / 319);
                int v = (int)Math.Floor((y + .5 - top) * 5 / (192 * scale));
                if (flipX) u = 6 - u;
                if (flipY) v = 4 - v;
                var expected = v is < 0 or >= 5 ? bars : image.Pixels.AsSpan((v * 7 + u) * 4, 4);
                if (!result.Rgba.AsSpan((y * 319 + x) * 4, 4).SequenceEqual(expected))
                    throw new InvalidDataException($"Unexpected pixel ({x},{y}) for flip ({flipX},{flipY})");
            }
        }
        Console.WriteLine("GPU pitch 7x5 to 319x197 passed all pixels in four orientations");
    }
}
