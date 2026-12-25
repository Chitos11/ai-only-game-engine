using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Engine.Windows;

/// <summary>Uploads top-down, packed ARGB pixels to a reusable Windows drawing surface.</summary>
public sealed class PixelSurface(int width, int height) : IDisposable
{
    private readonly Bitmap _image = new(width, height, PixelFormat.Format32bppArgb);
    private readonly int[] _staging = new int[checked(width * height)];

    /// <summary>Returns a borrowed image, updated in place on the next upload.</summary>
    public Image Upload(ReadOnlySpan<int> pixels)
    {
        if (pixels.Length != _staging.Length) throw new ArgumentException("Unexpected frame size.", nameof(pixels));
        pixels.CopyTo(_staging);
        var source = new Rectangle(0, 0, width, height);
        var data = _image.LockBits(source, ImageLockMode.WriteOnly, _image.PixelFormat);
        try { Marshal.Copy(_staging, 0, data.Scan0, pixels.Length); }
        finally { _image.UnlockBits(data); }
        return _image;
    }

    public void Draw(Graphics graphics, ReadOnlySpan<int> pixels, Rectangle target)
    {
        Upload(pixels);
        var source = new Rectangle(0, 0, width, height);
        var state = graphics.Save();
        try
        {
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(_image, target, source, GraphicsUnit.Pixel);
        }
        finally { graphics.Restore(state); }
    }

    public void Dispose() => _image.Dispose();
}
