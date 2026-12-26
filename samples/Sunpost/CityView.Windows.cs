using Engine.Rendering;
using Engine.Windows;

namespace Sunpost;

internal sealed class CityView : IDisposable
{
    public static readonly Size Size = CityFrame.Size;
    public static readonly RectangleF Pause = CityFrame.Pause;
    private static SpriteSheet CreateCourier()
    {
        byte[] rgba = CourierArt.Rgba();
        using var bitmap = new Bitmap(100, 20);
        for (int i = 0; i < rgba.Length; i += 4)
            if (rgba[i + 3] != 0)
                bitmap.SetPixel(i / 4 % 100, i / 400, Color.FromArgb(rgba[i + 3], rgba[i], rgba[i + 1], rgba[i + 2]));
        return SpriteSheet.FromBitmap(bitmap, 20, 20);
    }

    private readonly SpriteSheet _courier = CreateCourier();
    private readonly Frame2D _frame = new();

    public void Draw(Graphics g, CourierGame game, bool paused = false, PointF? pointer = null, string note = "")
    {
        CityFrame.Draw(game, _frame, paused, pointer, note);
        _frame.End();
        Paint(g, _frame);
    }

    public void Paint(Graphics g, Frame2D frame)
    {
        FrameRenderer.Draw(g, frame, ResolveImage);
    }

    private Image ResolveImage(string name) => name == "courier" ? _courier.Image :
        throw new InvalidOperationException($"Unknown sprite '{name}'.");

    public void Dispose() => _courier.Dispose();
}
