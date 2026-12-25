#if WINDOWS
using System.Drawing.Drawing2D;
using Engine.Windows;
using Engine.Rendering;

static class Reference
{
    public static byte[] Draw(Frame2D list, int width, int height, Dictionary<string, ImageData> images,
        Func<Lettering, Font?>? font = null)
    {
        var sources = new Dictionary<string, Bitmap>();
        try
        {
            using var bitmap = new Bitmap(width, height);
            using (var g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.FromArgb(6, 10, 20));
                var view = Viewport.Fit(new(width, height), new(list.Width, list.Height));
                g.TranslateTransform(view.Left, view.Top);
                g.ScaleTransform(view.Scale, view.Scale);
                g.SetClip(new Rectangle(0, 0, list.Width, list.Height));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (font != null) g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                FrameRenderer.Draw(g, list, name =>
                {
                    if (sources.TryGetValue(name, out var image)) return image;
                    var data = images[name];
                    sources.Add(name, image = new Bitmap(data.Width, data.Height));
                    var p = data.Pixels;
                    for (int y = 0, i = 0; y < data.Height; y++)
                    for (int x = 0; x < data.Width; x++, i += 4)
                        image.SetPixel(x, y, Color.FromArgb(p[i+3], p[i], p[i+1], p[i+2]));
                    return image;
                }, font);
            }
            return ImageData.Create(width, height, bitmap.GetPixel).Pixels;
        }
        finally { foreach (var source in sources.Values) source.Dispose(); }
    }
}
#endif
