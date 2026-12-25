using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Engine.Rendering;

namespace Engine.Windows;

/// <summary>Replay portable commands over the host's existing letterbox transform and clip.</summary>
public static class FrameRenderer
{
    public static void Draw(Graphics graphics, Frame2D frame, Func<string, Image>? image = null)
    {
        for (int i = 0; i < frame.Count;)
        {
            var layer = frame[i].Layer;
            var state = graphics.Save();
            try
            {
                Apply(graphics, layer);
                do { DrawOne(graphics, frame[i++], image); }
                while (i < frame.Count && ReferenceEquals(frame[i].Layer, layer));
            }
            finally { graphics.Restore(state); }
        }
    }

    private static void Apply(Graphics g, Layer? layer)
    {
        if (layer == null) return;
        Apply(g, layer.Parent);
        if (layer.Clip is { } clip) g.SetClip(clip, CombineMode.Intersect);
        else if (layer.Degrees is { } degrees) g.RotateTransform(degrees);
        else
        {
            var m = layer.Local;
            using var matrix = new Matrix(m.M11, m.M12, m.M21, m.M22, m.M31, m.M32);
            g.MultiplyTransform(matrix);
        }
    }

    private static void DrawOne(Graphics g, DrawCommand c, Func<string, Image>? image)
    {
        var box = c.Box;
        if (c.Stroke > 0)
        {
            using var pen = new Pen(c.Color, c.Stroke);
            if (!c.Dashes.IsEmpty) pen.DashPattern = c.Dashes.ToArray();
            switch (c.Kind)
            {
                case Shape.Rectangle: g.DrawRectangle(pen, box); break;
                case Shape.Ellipse: g.DrawEllipse(pen, box); break;
                case Shape.Arc: g.DrawArc(pen, box, c.Start, c.Sweep); break;
                case Shape.Lines: g.DrawLines(pen, c.Points.Span); break;
                default: throw new InvalidOperationException($"Unsupported stroke {c.Kind}");
            }
            return;
        }

        switch (c.Kind)
        {
            case Shape.LinearGradient:
                var fill = c.Gradient!;
                using (var brush = fill.Start is { } start && fill.End is { } end
                    ? new LinearGradientBrush(start, end, c.Color, fill.EndColor)
                    : new LinearGradientBrush(box, c.Color, fill.EndColor, fill.Angle))
                    g.FillRectangle(brush, box);
                return;
            case Shape.RadialGradient:
                using (var path = new GraphicsPath())
                {
                    path.AddEllipse(box);
                    using var glow = new PathGradientBrush(path)
                    {
                        CenterColor = c.Color, SurroundColors = [c.Gradient!.EndColor]
                    };
                    glow.SetSigmaBellShape(1f);
                    g.FillPath(glow, path);
                }
                return;
            case Shape.Sprite:
                if (image == null) throw new InvalidOperationException($"Missing image resolver for '{c.Image}'.");
                Sprite(g, c, image(c.Image!));
                return;
        }

        using var solid = new SolidBrush(c.Color);
        switch (c.Kind)
        {
            case Shape.Rectangle: g.FillRectangle(solid, box); break;
            case Shape.Polygon: g.FillPolygon(solid, c.Points.Span); break;
            case Shape.Ellipse: g.FillEllipse(solid, box); break;
            case Shape.Text:
                var text = c.Text!;
                using (var face = new Font(text.Font, text.Size, text.Bold ? FontStyle.Bold : FontStyle.Regular,
                           GraphicsUnit.Pixel))
                using (var format = new StringFormat
                       { Alignment = (StringAlignment)text.Align, LineAlignment = StringAlignment.Center })
                {
                    if (text.PointAnchor)
                    {
                        g.DrawString(text.Value, face, solid, box.X + box.Width / 2, box.Y + box.Height / 2, format);
                    }
                    else
                    {
                        format.Trimming = StringTrimming.EllipsisCharacter;
                        format.FormatFlags = StringFormatFlags.NoWrap;
                        g.DrawString(text.Value, face, solid, box, format);
                    }
                }
                break;
            default: throw new InvalidOperationException($"Unsupported fill {c.Kind}");
        }
    }

    private static void Sprite(Graphics g, DrawCommand c, Image pixels)
    {
        var b = c.Box;
        float x = c.FlipX ? b.Right : b.Left, y = c.FlipY ? b.Bottom : b.Top;
        PointF[] corners = [new(x, y), new(c.FlipX ? b.Left : b.Right, y), new(x, c.FlipY ? b.Top : b.Bottom)];
        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix
        {
            Matrix00 = c.Color.R / 255f, Matrix11 = c.Color.G / 255f,
            Matrix22 = c.Color.B / 255f, Matrix33 = c.Color.A / 255f
        });
        g.DrawImage(pixels, corners, c.Source, GraphicsUnit.Pixel, attributes);
    }
}
