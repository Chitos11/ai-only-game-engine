using System.Drawing.Drawing2D;
using System.Numerics;

namespace Engine.Windows;

public sealed class SpriteSheet : IDisposable
{
    internal Bitmap Pixels { get; }
    /// <summary>Borrowed atlas for frame rendering. The sheet owns the image.</summary>
    public Image Image => Pixels;
    private readonly int _width, _height, _columns;
    public int Count { get; }

    private SpriteSheet(Bitmap bitmap, int width, int height)
    {
        Pixels = bitmap;
        _width = width;
        _height = height;
        _columns = bitmap.Width / width;
        Count = checked(_columns * (bitmap.Height / height));
    }

    public static SpriteSheet Load(string path, int width, int height)
    {
        using var image = new Bitmap(path);
        return FromBitmap(image, width, height);
    }

    public static SpriteSheet FromBitmap(Bitmap image, int width, int height)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (image.Width % width != 0 || image.Height % height != 0)
            throw new InvalidDataException($"Frame size {width}x{height} must divide the image dimensions.");
        return new(new Bitmap(image), width, height);
    }

    internal Rectangle Source(int frame)
    {
        if ((uint)frame >= Count) throw new ArgumentOutOfRangeException(nameof(frame));
        return new(frame % _columns * _width, frame / _columns * _height, _width, _height);
    }

    public void Dispose() => Pixels.Dispose();
}

/// <summary>Immediate drawing in logical pixels. Scopes preserve the host's letterbox transform.</summary>
public sealed class Canvas2D(Graphics graphics)
{
    private sealed class Scope(Graphics g, GraphicsState state) : IDisposable
    {
        public void Dispose() => g.Restore(state);
    }

    public IDisposable Transform(Matrix3x2 view)
    {
        using var matrix = new Matrix(view.M11, view.M12, view.M21, view.M22, view.M31, view.M32);
        var scope = new Scope(graphics, graphics.Save());
        graphics.MultiplyTransform(matrix);
        return scope;
    }

    public IDisposable Clip(RectangleF area)
    {
        var scope = new Scope(graphics, graphics.Save());
        graphics.SetClip(area, CombineMode.Intersect);
        return scope;
    }

    public void Sprite(SpriteSheet sheet, int frame, RectangleF area, bool flipX = false, float radians = 0)
    {
        var source = sheet.Source(frame);
        var state = graphics.Save();
        try
        {
            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.TranslateTransform(area.X + area.Width / 2, area.Y + area.Height / 2);
            if (radians != 0) graphics.RotateTransform(radians * 180 / MathF.PI);
            if (flipX) graphics.ScaleTransform(-1, 1);
            graphics.DrawImage(sheet.Pixels, new RectangleF(-area.Width / 2, -area.Height / 2, area.Width, area.Height),
                source, GraphicsUnit.Pixel);
        }
        finally { graphics.Restore(state); }
    }

    public void Fill(RectangleF area, Color color)
    {
        using var brush = new SolidBrush(color);
        graphics.FillRectangle(brush, area);
    }

    public void Bar(RectangleF bounds, float fraction, Color filled, Color empty)
    {
        Fill(bounds, empty);
        bounds.Width *= Math.Clamp(fraction, 0, 1);
        Fill(bounds, filled);
    }

    public void Label(string text, RectangleF area, Font font, Color color, StringAlignment align = StringAlignment.Center)
    {
        using var brush = new SolidBrush(color);
        using var format = new StringFormat
        {
            Alignment = align, LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap
        };
        graphics.DrawString(text, font, brush, area, format);
    }

    public void Button(string text, RectangleF area, Font font, Color foreground, Color background, PointF? pointer)
    {
        bool hot = pointer.HasValue && area.Contains(pointer.Value);
        Fill(area, hot ? foreground : background);
        Label(text, area, font, hot ? background : foreground);
    }
}
