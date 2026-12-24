using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Engine.Windows;

/// <summary>Top-down straight-alpha ARGB data suitable for a sprite texture upload.</summary>
public sealed record SpritePixels(int Width, int Height, int[] Argb)
{
    public static SpritePixels Load(string path)
    {
        using var source = new Bitmap(path);
        return FromBitmap(source);
    }

    public static SpritePixels FromBitmap(Bitmap source)
    {
        int width = source.Width, height = source.Height;
        var pixels = new int[checked(width * height)];
        var data = source.LockBits(new(0, 0, width, height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            for (int y = 0; y < height; y++)
                Marshal.Copy(data.Scan0 + y * data.Stride, pixels, y * width, width);
        }
        finally { source.UnlockBits(data); }
        return new(width, height, pixels);
    }
}
