using System.Drawing.Imaging;

namespace Engine.Windows.Tests;

public class PresentationTests
{
    [Fact]
    public void WinFormsCallbackFaultReturnsToTheCallerWithoutADialog()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new GameWindow("test", new(640, 400), 60, _ => { }, _ => { }, () => { })
                {
                    Opacity = 0, ShowInTaskbar = false, WindowState = FormWindowState.Minimized
                };
                window.Shown += (_, _) => window.BeginInvoke(() => throw new InvalidOperationException("callback"));
                window.Run();
            }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)));
        Assert.Equal("callback", Assert.IsType<InvalidOperationException>(failure).Message);
    }

    [Fact]
    public void FramebufferDrawsArgbRowsWithoutFlipping()
    {
        using var surface = new PixelSurface(2, 2);
        using var output = new Bitmap(2, 2);
        using var g = Graphics.FromImage(output);
        var bounds = new Rectangle(0, 0, 2, 2);
        surface.Draw(g, [Color.Red.ToArgb(), Color.Lime.ToArgb(), Color.Blue.ToArgb(), Color.White.ToArgb()], bounds);
        Assert.Equal(Color.Red.ToArgb(), output.GetPixel(0, 0).ToArgb());
        Assert.Equal(Color.White.ToArgb(), output.GetPixel(1, 1).ToArgb());
        Assert.Throws<ArgumentException>(() => surface.Draw(g, [1], bounds));
    }

    [Fact]
    public void ViewportMappingIgnoresBarsAndMapsToLogicalPixels()
    {
        var layout = Viewport.Fit(new(800, 800), new(600, 300));
        Assert.Null(layout.Pointer(new(100, 150)));
        Assert.Equal(new PointF(300, 150), layout.Pointer(new(400, 400)));
        Assert.Null(layout.Pointer(new(400, 600)));
        Assert.Equal(new PointF(0, 0), layout.Pointer(new(0, 200)));
    }

    [Fact]
    public void SpriteFrameAndUiStayInTheirOwnCoordinateSystems()
    {
        using var source = new Bitmap(4, 2);
        using (var paint = Graphics.FromImage(source))
        {
            paint.Clear(Color.Red);
            paint.FillRectangle(Brushes.Lime, 2, 0, 2, 2);
        }
        var file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        try
        {
            source.Save(file, ImageFormat.Png);
            using var sheet = SpriteSheet.Load(file, 2, 2);
            using var copy = SpriteSheet.FromBitmap(source, 2, 2);
            Assert.Equal(sheet.Count, copy.Count);
            Assert.Equal(2, sheet.Count);
            using var buffer = new Bitmap(100, 80);
            using var g = Graphics.FromImage(buffer);
            var canvas = new Canvas2D(g);
            using (canvas.Transform(System.Numerics.Matrix3x2.CreateTranslation(50, 0)))
                canvas.Sprite(sheet, 1, new RectangleF(0, 0, 20, 20));
            canvas.Bar(new(0, 0, 30, 20), 0.5f, Color.Blue, Color.Red);
            Assert.Equal(Color.Blue.ToArgb(), buffer.GetPixel(6, 10).ToArgb());
            Assert.Equal(Color.Red.ToArgb(), buffer.GetPixel(23, 10).ToArgb());
            Assert.Equal(Color.Lime.ToArgb(), buffer.GetPixel(60, 10).ToArgb());
            Assert.Throws<ArgumentOutOfRangeException>(() => canvas.Sprite(sheet, 2, new(0, 0, 10, 10)));
            Assert.Throws<InvalidDataException>(() => SpriteSheet.Load(file, 3, 2));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void LoadWavAndMuteWithoutAnAudioDevice()
    {
        using var sounds = new SoundBank { Muted = true };
        sounds.Load("gem", Path.Combine(AppContext.BaseDirectory, "pickup.wav"));
        Assert.False(sounds.Play("gem"));
        Assert.Throws<KeyNotFoundException>(() => sounds.Play("missing"));
        Assert.Throws<ArgumentException>(() => sounds.Load("gem", "missing.wav"));
    }
}
