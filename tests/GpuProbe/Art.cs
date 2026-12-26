using Sunpost;

internal record ImageData(int Width, int Height, byte[] Pixels)
{
    public static ImageData Create(int w, int h, Func<int, int, Color> pixel)
    {
        var bytes = new byte[w * h * 4];
        for (int y = 0, i = 0; y < h; y++)
        for (int x = 0; x < w; x++)
        {
            var c = pixel(x, y);
            bytes[i++] = c.R; bytes[i++] = c.G; bytes[i++] = c.B; bytes[i++] = c.A;
        }
        return new(w, h, bytes);
    }

    public static Dictionary<string, ImageData> Images()
    {
        Color[] colors = [Color.Red, Color.Lime, Color.Blue, Color.Yellow];
        return new()
        {
            ["tile"] = Create(4, 4, (x, y) => colors[x / 2 + 2 * (y / 2)]),
            ["scene3d"] = Create(1024, 576, (x, y) => Color.FromArgb(30 + x / 8, 65 + y / 4, 135)),
            ["courier"] = new(100, 20, CourierArt.Rgba())
        };
    }
}
