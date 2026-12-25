using System.Drawing;
using System.Numerics;
using Engine.Rendering;

namespace Engine.Tests;

public sealed class FrameContactTests
{
    [Fact]
    public void ContactCannotLeaveASliverOrAHitAtAClipCorner()
    {
        var frame = new Frame2D();
        frame.Begin(960, 640);
        frame.Rectangle(new(960, 5, 40, 180), Color.Red);
        using (frame.Clip(new(193, 388, 432, 100)))
            frame.Rectangle(new(286, 488, 168, 54), Color.Red);
        using (frame.Clip(new(231, 289, 105, 48)))
            frame.Ellipse(new(201, 237, 60, 52), Color.Red);
        // The corner is exactly on the circle (21² + 20² = 29²).
        using (frame.Clip(new(121, 120, 10, 10)))
            frame.Ellipse(new(71, 71, 58, 58), Color.Red);
        frame.End();

        Vector2[] contacts = [new(960, 95), new(370, 488), new(231, 289), new(121, 120)];
        Assert.All(contacts, (p, i) =>
            Assert.Equal((false, false), (frame[i].Visible(960, 640), frame[i].Covers(p))));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.001f)]
    [InlineData(1f)]
    public void ClipsInsideAStrokeMustExtendPastItsInnerEdge(float overlap)
    {
        var frame = new Frame2D();
        frame.Begin(960, 640);
        using (frame.Clip(new(5, 5, 14 + overlap, 10)))
            frame.Rectangle(new(0, 0, 20, 20), Color.Red, 2);
        // The inner radius is 265. The clip starts at (300 - 247, 300 - 96).
        using (frame.Clip(new(53 - overlap, 204, 1, 1)))
            frame.Ellipse(new(34, 34, 532, 532), Color.Red, 2);
        frame.End();

        Vector2[] probes = [new(19 + overlap / 2, 10), new(53 - overlap / 2, 204)];
        Assert.All(probes, (p, i) =>
            Assert.Equal((overlap > 0, overlap > 0), (frame[i].Visible(960, 640), frame[i].Covers(p))));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(.001f)]
    [InlineData(1f)]
    public void OnlyPositiveOverlapIsVisibleAtEveryClipAndViewportEdge(float overlap)
    {
        var random = new Random(41329);
        var frame = new Frame2D();
        var viewport = new RectangleF(0, 0, 960, 640);
        for (int sample = 0; sample < 1000; ++sample)
        {
            var clip = new RectangleF(random.Next(1, 480), random.Next(1, 320),
                random.Next(2, 480), random.Next(2, 320));
            foreach (var edge in new[] { viewport, clip })
            {
                float x = random.Next((int)edge.Left + 1, (int)edge.Right);
                float y = random.Next((int)edge.Top + 1, (int)edge.Bottom);
                Check(edge, new(edge.Left, y), Vector2.UnitX);
                Check(edge, new(edge.Right, y), -Vector2.UnitX);
                Check(edge, new(x, edge.Top), Vector2.UnitY);
                Check(edge, new(x, edge.Bottom), -Vector2.UnitY);
            }
        }

        void Check(RectangleF edge, Vector2 point, Vector2 inward)
        {
            // Put the middle of each shape's side on the edge, then slide it in.
            var radii = new Vector2(random.Next(1, 160), random.Next(1, 120));
            var origin = point - radii + inward * (new Vector2(overlap) - radii);
            var box = new RectangleF(origin.X, origin.Y, 2 * radii.X, 2 * radii.Y);
            frame.Begin(960, 640);
            using (edge == viewport ? null : frame.Clip(edge))
            {
                frame.Rectangle(box, Color.Red);
                frame.Ellipse(box, Color.Red);
                frame.Polygon(Color.Red, new(box.Left, box.Top), new(box.Right, box.Top),
                    new(box.Right, box.Bottom), new(box.Left, box.Bottom));
                frame.Text("X", box, "Arial", 12, Color.Red);
            }
            frame.End();
            var probe = point + inward * (overlap / 2);
            for (int i = 0; i < frame.Count; ++i)
            {
                var command = frame[i];
                if (command.Visible(960, 640) != (overlap > 0) || command.Covers(probe) != (overlap > 0))
                    Assert.Fail($"{command.Kind} {box}, edge {edge}, probe {probe}, overlap {overlap}");
            }
        }
    }
}
