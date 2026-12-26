using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Engine.Rendering;

namespace Engine.Windows;

/// <summary>Desktop copies of the manifest pixels, owned for the lifetime of a window or capture.</summary>
public sealed class SpriteBitmaps : IDisposable
{
    private readonly Dictionary<string, Bitmap> bitmaps = new(StringComparer.Ordinal);

    public SpriteBitmaps(SpriteImages images)
    {
        try
        {
            foreach (var sheet in images.Entries)
            {
                var image = sheet.Pixels;
                var bitmap = new Bitmap(image.Width, image.Height, PixelFormat.Format32bppArgb);
                bitmaps.Add(sheet.Name, bitmap);
                Copy(image, bitmap);
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static void Copy(PngImage image, Bitmap bitmap)
    {
        var data = bitmap.LockBits(new(0, 0, image.Width, image.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            var row = new int[image.Width];
            var rgba = image.Rgba.Span;
            for (int y = 0; y < image.Height; y++)
            {
                for (int x = 0; x < row.Length; x++)
                {
                    int i = (y * image.Width + x) * 4;
                    row[x] = rgba[i + 3] << 24 | rgba[i] << 16 | rgba[i + 1] << 8 | rgba[i + 2];
                }
                Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
            }
        }
        finally { bitmap.UnlockBits(data); }
    }

    public Image Get(string name) => bitmaps[name];

    public void Dispose()
    {
        foreach (var bitmap in bitmaps.Values) bitmap.Dispose();
        bitmaps.Clear();
    }
}
