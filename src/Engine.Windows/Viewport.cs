namespace Engine.Windows;

public readonly record struct Viewport(float Left, float Top, float Scale, Size Canvas)
{
    public static Viewport Fit(Size window, Size canvas)
    {
        if (window.Width <= 0 || window.Height <= 0) throw new ArgumentOutOfRangeException(nameof(window));
        if (canvas.Width <= 0 || canvas.Height <= 0) throw new ArgumentOutOfRangeException(nameof(canvas));
        float scale = Math.Min((float)window.Width / canvas.Width, (float)window.Height / canvas.Height);
        return new((window.Width - canvas.Width * scale) / 2, (window.Height - canvas.Height * scale) / 2,
            scale, canvas);
    }

    public PointF? Pointer(Point point)
    {
        float x = (point.X - Left) / Scale, y = (point.Y - Top) / Scale;
        return x >= 0 && y >= 0 && x < Canvas.Width && y < Canvas.Height ? new PointF(x, y) : null;
    }
}
