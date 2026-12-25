using System.Drawing;
using Engine.Rendering;

// Shared with the pinned Windows build. Use the same input on each implementation.
public static class EmptyShapes
{
    public static void Record(Frame2D f, int axis)
    {
        foreach (var draw in Cases(axis)) draw(f);
    }

    public static Action<Frame2D>[] Cases(int axis)
    {
        var box = new RectangleF(5, 5, axis == 0 ? 0 : 10, axis == 1 ? 0 : 10);
        var normal = new RectangleF(5, 5, 10, 10);
        return
        [
            f => f.Rectangle(box, Color.Red, 1),
            f => f.Polygon(Color.Red, new(5, 5), new(5, 5), new(5, 5)),
            f => f.Lines(Color.Red, 2, [new(5, 5), new(5, 5)]),
            f => f.Ellipse(box, Color.Red, 2),
            f => f.Arc(box, 0, 90, Color.Red, 2),
            f => f.Sprite("empty", normal, box),
            f => f.Sprite("empty", box, normal),
            f => f.Text("test", box, "Arial", 10, Color.Red, pointAnchor: true),
            f => f.LinearGradient(box, Color.Blue, Color.Red, 90),
            f => f.RadialGradient(box, Color.Blue, Color.Red),
        ];
    }
}
