using Engine.Rendering;
using Engine.Windows;

namespace Sunpost;

internal sealed class CityView : IDisposable
{
    public static readonly Size Size = CityFrame.Size;
    public static readonly RectangleF Pause = CityFrame.Pause;
    private readonly SpriteSheet _courier = CourierArt.Create();
    private readonly Frame2D _frame = new();

    public void Draw(Graphics g, CourierGame game, bool paused = false, PointF? pointer = null, string note = "")
    {
        CityFrame.Draw(game, _frame, paused, pointer, note);
        _frame.End();
        FrameRenderer.Draw(g, _frame, ResolveImage);
    }

    private Image ResolveImage(string name) => name == "courier" ? _courier.Image :
        throw new InvalidOperationException($"Unknown sprite '{name}'.");

    public void Dispose() => _courier.Dispose();
}
