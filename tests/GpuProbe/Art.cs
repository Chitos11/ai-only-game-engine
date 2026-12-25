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
        using var art = CourierArt.Create();
        Color[] colors = [Color.Red, Color.Lime, Color.Blue, Color.Yellow];
        return new()
        {
            ["tile"] = Create(4, 4, (x, y) => colors[x / 2 + 2 * (y / 2)]),
            ["scene3d"] = Create(1024, 576, (x, y) => Color.FromArgb(30 + x / 8, 65 + y / 4, 135)),
            ["courier"] = Create(100, 20, ((Bitmap)art.Image).GetPixel)
        };
    }
}

#if !WINDOWS
// Run the actual CourierArt palette code without System.Drawing.Common on Linux.
namespace Sunpost
{
    internal sealed class Bitmap(int w, int h) : IDisposable
    {
        readonly Color[,] pixels = new Color[w, h];
        public void SetPixel(int x, int y, Color value) => pixels[x, y] = value;
        public Color GetPixel(int x, int y) => pixels[x, y];
        public void Dispose() { }
    }
}

namespace Engine.Windows
{
    internal sealed class SpriteSheet(Sunpost.Bitmap image) : IDisposable
    {
        public Sunpost.Bitmap Image => image;
        public static SpriteSheet FromBitmap(Sunpost.Bitmap image, int w, int h) => new(image);
        public void Dispose() { }
    }
}
#endif
