using System.Drawing;

namespace Engine.Rendering;

/// <summary>Grow one canvas axis to keep the whole base visible in a drawable of any aspect ratio.</summary>
public sealed class CanvasExpansion
{
    public Size Basis { get; }
    public Size? Maximum { get; }

    public CanvasExpansion(Size basis, Size? maximum = null)
    {
        if (basis.Width <= 0 || basis.Height <= 0)
            throw new ArgumentException("Canvas dimensions must be positive.", nameof(basis));
        if (maximum is { } max && (max.Width < basis.Width || max.Height < basis.Height))
            throw new ArgumentException("The maximum canvas must contain the base canvas.", nameof(maximum));
        Basis = basis;
        Maximum = maximum;
    }

    public CanvasView Fit(Size window)
    {
        if (window.Width <= 0 || window.Height <= 0)
            throw new ArgumentException("Drawable dimensions must be positive.", nameof(window));

        // Compare ratios and round in integer arithmetic, including for very thin windows.
        long wide = (long)window.Width * Basis.Height, tall = (long)window.Height * Basis.Width;
        bool horizontal = wide >= tall;
        long numerator = horizontal ? wide : tall;
        int denominator = horizontal ? window.Height : window.Width;
        int? limit = horizontal ? Maximum?.Width : Maximum?.Height;
        int extent = (int)Math.Min(limit ?? int.MaxValue, (numerator + denominator / 2) / denominator);
        var canvas = horizontal ? new Size(extent, Basis.Height) : new Size(Basis.Width, extent);

        // Absorb fractional canvas pixels across the drawable instead of leaving a seam at high zoom.
        var viewport = new RectangleF(PointF.Empty, window);
        if (limit.HasValue && numerator > (long)limit.Value * denominator)
        {
            if (horizontal)
            {
                viewport.Width = (float)((double)extent * denominator / Basis.Height);
                viewport.X = (window.Width - viewport.Width) / 2;
            }
            else
            {
                viewport.Height = (float)((double)extent * denominator / Basis.Width);
                viewport.Y = (window.Height - viewport.Height) / 2;
            }
        }
        return new(window, canvas, viewport);
    }
}

/// <summary>Drawable pixels, integer drawing units and their destination in drawable pixels.</summary>
public readonly record struct CanvasView(Size Window, Size Canvas, RectangleF Viewport)
{
    /// <summary>Convert a logical window position to canvas units. Margins are outside the canvas.</summary>
    public PointF? Pointer(PointF point, Size logical)
    {
        if (logical.Width <= 0 || logical.Height <= 0) return null;
        double x = (double)point.X * Window.Width / logical.Width - Viewport.X;
        double y = (double)point.Y * Window.Height / logical.Height - Viewport.Y;
        return x >= 0 && y >= 0 && x < Viewport.Width && y < Viewport.Height
            ? new PointF((float)(x * Canvas.Width / Viewport.Width), (float)(y * Canvas.Height / Viewport.Height))
            : null;
    }
}
