global using System.Drawing;
using System.Numerics;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.Rendering;
using Relay;
using Sunpost;
using Skyway;

internal readonly record struct Scene(string Name, Frame2D Frame, int Width, int Height);

internal static class Scenes
{
    static readonly Color Gold = Color.FromArgb(248, 184, 22), Blue = Color.FromArgb(32, 106, 226);

    public static Frame2D List(Action<Frame2D> draw, int width = 160, int height = 96)
    {
        var f = new Frame2D();
        f.Begin(width, height);
        draw(f);
        f.End();
        return f;
    }

    // Test-only access preserves the exact recorded transforms, clips and styles in both passes.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_commands")]
    static extern ref List<DrawCommand> Commands(Frame2D frame);

    public static Frame2D WithoutText(Frame2D source)
    {
        var copy = new Frame2D();
        copy.Begin(source.Width, source.Height);
        for (int i = 0; i < source.Count; ++i)
            if (source[i].Kind != Shape.Text) Commands(copy).Add(source[i]);
        copy.End();
        return copy;
    }

    static Frame2D At<T>(Simulation<T> game, string sample, int tick, Action<Frame2D> draw) where T : struct
    {
        foreach (var segment in Replay<T>.Read($"samples/{sample}/data/win.json").Inputs)
            for (int i = 0; i < segment.Ticks && game.Tick < tick; ++i)
                game.Step(segment.Input);
        if (game.Tick != tick) throw new Exception($"Replay stopped at {game.Tick}");
        var f = new Frame2D();
        draw(f);
        f.End();
        return f;
    }

    public static IEnumerable<Scene> All()
    {
        Scene Small(string name, Action<Frame2D> draw) => new(name, List(draw), 160, 96);
        yield return Small("rect", f =>
        {
            f.Rectangle(new(8, 9, 70, 48), Gold);
            f.Rectangle(new(60, 28, 85, 54), Blue, 6);
        });
        yield return Small("polygon", f =>
        {
            f.Polygon(Gold, new(9, 6), new(120, 46), new(64, 52), new(58, 88), new(34, 42));
            f.Polygon(Blue, new(90, 8), new(150, 84), new(86, 84), new(142, 8));
        });
        yield return Small("lines", f => f.Lines(Blue, 6, [new(8, 8), new(54, 81), new(130, 26), new(151, 63)]));
        yield return Small("ellipse", f =>
        {
            f.Ellipse(new(5, 9, 70, 75), Blue);
            f.Ellipse(new(82, 26, 70, 44), Gold, 5);
        });
        yield return Small("arcs", f =>
        {
            f.Arc(new(10, 15, 80, 60), -55, 198, Gold, 7);
            f.Arc(new(93, 10, 54, 76), 90, -210, Blue, 6);
        });
        yield return Small("dashes", f =>
        {
            f.Lines(Gold, 3, [new(4, 10), new(72, 10), new(152, 24)], [4, 2, 1]);
            f.Ellipse(new(20, 30, 116, 55), Blue, 3, [3, 2]);
        });
        yield return Small("angle", f => f.LinearGradient(new(8, 9, 144, 78), Gold, Blue, 33));
        yield return Small("points", f => f.LinearGradient(new(8, 8, 144, 80), Blue, Gold, new(2, 0), new(158, 90)));
        yield return Small("stops", f => f.LinearGradient(new(6, 8, 148, 80), 90,
            new(0, Blue), new(.36f, Color.Purple), new(.65f, Gold), new(1, Color.White)));
        yield return Small("radial", f => f.RadialGradient(new(8, 6, 144, 84), Gold, Blue));
        yield return Small("sprites", f =>
        {
            using var style = f.Group(pixelated: true);
            f.Sprite("tile", new(0, 0, 4, 4), new(6, 6, 72, 84), flipX: true, flipY: true);
            f.Sprite("tile", new(1, 1, 2, 2), new(84, 4, 64, 40), tint: Color.FromArgb(160, 205, 160, 250));
        });
        // GDI+ samples outside the source rectangle. Compare this draw to a CPU oracle.
        yield return Small("bilinear", f => f.Sprite("tile", new(0, 0, 4, 4), new(84, 49, 64, 40)));
        yield return Small("clip", f =>
        {
            using var pos = f.Translate(80, 48);
            using var first = f.Clip(new(-56, -30, 112, 60));
            using var turn = f.Rotate(32);
            using var second = f.Clip(new(-39, -39, 78, 78));
            using var scale = f.Transform(Matrix3x2.CreateScale(1.5f, .8f));
            f.Rectangle(new(-90, -90, 180, 180), Gold);
            f.Rectangle(new(-9, -70, 18, 140), Blue);
        });
        yield return new("fit", List(f => f.Rectangle(new(-3, -3, 166, 102), Blue)), 240, 200);
        yield return new("order", Order("normal"), 160, 96);

        var relay = RelayGame.Load("samples/Relay/data/level.json");
        yield return new("relay", At(relay, "Relay", 267, f => RelayFrame.Draw(relay, f)), 1200, 760);
        var courier = CourierGame.Load("samples/Sunpost/data/level.json");
        yield return new("sunpost", At(courier, "Sunpost", 205, f => CityFrame.Draw(courier, f)), 960, 640);
        var sky = SkyGame.Load("samples/Skyway/data/level.json");
        yield return new("skyway", At(sky, "Skyway", 190, f => SkyFrame.Draw(sky, f)), 1024, 636);
    }

    public static Frame2D Order(string fault) => List(f =>
    {
        using var style = f.Group(smooth: false);
        f.Rectangle(new(0, 0, 160, 96), Color.FromArgb(35, 24, 40));
        using var clip = fault == "clip" ? null : f.Clip(new(12, 10, 128, 75));
        void Bottom() => f.Rectangle(new(fault == "move" ? 23 : 21, 5, 70, 70), Gold);
        void Top() => f.Rectangle(new(45, 30, 110, 58), Color.FromArgb(154, Blue));
        if (fault == "swap") { Top(); Bottom(); }
        else { Bottom(); Top(); }
    });
}
