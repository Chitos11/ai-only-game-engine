using System.Drawing;
using Engine.Cli;
using Engine.Rendering;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class CanvasTests(ITestOutputHelper log)
{
    private static readonly Size Basis = new(800, 450);
    private static readonly CanvasExpansion Expand = new(Basis);

    [Theory]
    [InlineData(800, 450, 800, 450)]
    [InlineData(1920, 1080, 800, 450)]
    [InlineData(2520, 1080, 1050, 450)]
    [InlineData(2560, 1080, 1067, 450)]
    [InlineData(3840, 1080, 1600, 450)]
    [InlineData(1024, 768, 800, 600)]
    [InlineData(1080, 1920, 800, 1422)]
    [InlineData(1080, 2520, 800, 1867)]
    [InlineData(1, 1, 800, 800)]
    [InlineData(1, 8192, 800, 6553600)]
    [InlineData(8192, 1, 3686400, 450)]
    [InlineData(2000000000, 1000000000, 900, 450)]
    [InlineData(1, int.MaxValue, 800, int.MaxValue)]
    public void GrowsOneAxisAndCoversEveryPixel(int w, int h, int cw, int ch)
    {
        var view = Expand.Fit(new(w, h));
        Assert.Equal(new Size(w, h), view.Window);
        Assert.Equal(new Size(cw, ch), view.Canvas);
        Assert.Equal(new RectangleF(0, 0, w, h), view.Viewport);
    }

    [Fact]
    public void CapsCenterTheContentAndExcludeTheMargins()
    {
        var capped = new CanvasExpansion(Basis, new Size(1000, 600));
        var wide = capped.Fit(new(3200, 900));
        Assert.Equal(new Size(1000, 450), wide.Canvas);
        Assert.Equal(new RectangleF(600, 0, 2000, 900), wide.Viewport);
        Assert.Null(wide.Pointer(new(299, 0), new(1600, 450)));
        Assert.Equal(PointF.Empty, wide.Pointer(new(300, 0), new(1600, 450)));
        Assert.Null(wide.Pointer(new(1300, 0), new(1600, 450)));
        var tall = capped.Fit(new(1600, 2000));
        Assert.Equal(new Size(800, 600), tall.Canvas);
        Assert.Equal(new RectangleF(0, 400, 1600, 1200), tall.Viewport);
        Assert.Throws<ArgumentException>(() => new CanvasExpansion(Basis, new Size(799, 450)));
        Assert.Throws<ArgumentException>(() => new CanvasExpansion(new(800, 0)));
        Assert.Throws<ArgumentException>(() => Expand.Fit(Size.Empty));
    }

    [Fact]
    public void TenThousandWindowsRespectBoundsAndOnlyCapsCanLeaveMargins()
    {
        var random = new Random(42);
        for (int i = 0; i < 10_000; ++i)
        {
            var pixels = new Size(random.Next(1, 32000), random.Next(1, 32000));
            var max = new Size(random.Next(800, 2600), random.Next(450, 1800));
            var full = Expand.Fit(pixels);
            var fit = new CanvasExpansion(Basis, max).Fit(pixels);
            Assert.Equal(new RectangleF(Point.Empty, pixels), full.Viewport);
            double scale = Math.Min(pixels.Width / 800d, pixels.Height / 450d);
            Assert.InRange(Math.Abs(pixels.Width / scale - full.Canvas.Width), 0, .500001);
            Assert.InRange(Math.Abs(pixels.Height / scale - full.Canvas.Height), 0, .500001);
            Assert.Equal(Math.Min(full.Canvas.Width, max.Width), fit.Canvas.Width);
            Assert.Equal(Math.Min(full.Canvas.Height, max.Height), fit.Canvas.Height);
            Assert.True(fit.Canvas.Width >= 800 && fit.Canvas.Height >= 450);
            Assert.True(fit.Canvas.Width == 800 || fit.Canvas.Height == 450);
            if (fit.Canvas.Width < max.Width) Assert.InRange(fit.Viewport.X, 0, .5f);
            if (fit.Canvas.Height < max.Height) Assert.InRange(fit.Viewport.Y, 0, .5f);
        }
    }

    [Theory]
    [InlineData(800, 450, 800, 450)]
    [InlineData(2560, 1080, 1280, 540)]
    [InlineData(1080, 1920, 720, 1280)]
    [InlineData(1601, 1201, 1000, 750)]
    [InlineData(1, 1, 1, 1)]
    public void CornersAndButtonEdgesRoundTripInDrawablePixels(int w, int h, int lw, int lh)
    {
        var view = Expand.Fit(new(w, h));
        Size logical = new(lw, lh);
        var layout = Buttons();
        layout.Arrange(view.Canvas);
        Rectangle box = layout["buy"].Bounds;
        void RoundTrip(float x, float y)
        {
            var pos = view.Pointer(new(x * lw / w, y * lh / h), logical);
            Assert.True(pos.HasValue);
            Assert.InRange(Math.Abs(pos.Value.X * w / view.Canvas.Width - x), 0, 1);
            Assert.InRange(Math.Abs(pos.Value.Y * h / view.Canvas.Height - y), 0, 1);
        }
        foreach (float x in new[] { 0, w - .5f, (float)box.Left * w / view.Canvas.Width, (float)box.Right * w / view.Canvas.Width })
            foreach (float y in new[] { 0, h - .5f, (float)box.Top * h / view.Canvas.Height, (float)box.Bottom * h / view.Canvas.Height })
                RoundTrip(x, y);
        UiElement? Hit(float x) => layout.HitTest(view.Pointer(new(x * lw / view.Canvas.Width,
            (box.Y + 5f) * lh / view.Canvas.Height), logical));
        Assert.Null(Hit(box.Left - .01f));
        Assert.Equal(layout["buy"], Hit(box.Left + .01f));
        Assert.Null(Hit(box.Right + .01f));
    }

    private static UiLayout Buttons() => UiLayout.Parse("""
        {"format":1,"root":{"kind":"box","name":"root","children":[
            {"kind":"button","name":"back","width":25,"height":25},
            {"kind":"button","name":"buy","width":40,"height":20,"anchor":"center"},
            {"kind":"button","name":"wide","x":820,"width":20,"height":20}]}}
        """);

    [Fact]
    public void ResizingDropsHeldAndInaccessiblePressesOnly()
    {
        var ui = Buttons();
        ui.Arrange(new(1000, 450));
        foreach (var p in new PointF[] { new(821, 1), new(500, 225) })
        {
            ui.PointerDown(p);
            ui.PointerUp(p);
        }
        ui.PointerDown(new(500, 225));
        ui.CancelHold();
        ui.Arrange(Basis);
        ui.PointerUp(new(400, 225));
        Assert.True(ui["buy"].Focused);
        Assert.Same(ui["buy"], ui.TakePress());
        Assert.Null(ui.TakePress());
    }

    [Fact]
    public void BeginNamesBothSizes()
    {
        var frame = new Frame2D { View = Expand.Fit(new(1080, 1920)) };
        Assert.Equal(new Size(800, 1422), frame.CanvasSize);
        var error = Assert.Throws<ArgumentException>(() => frame.Begin(800, 450));
        Assert.Contains("800x1422", error.Message);
        Assert.Contains("800x450", error.Message);
    }

    [Fact]
    public void VeryThinDrawablesSupportCenteredAndFarEdgeButtons()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"root","children":[
              {"kind":"button","name":"first","width":10,"height":10},
              {"kind":"button","name":"center","anchor":"center","width":10,"height":10},
              {"kind":"button","name":"last","anchor":"bottomRight","width":10,"height":10}]}}
            """);
        var canvas = Expand.Fit(new(1, int.MaxValue)).Canvas;
        ui.ArrangeCanvas(canvas);
        Assert.True(ui["last"].CanPress);
        Assert.Equal(int.MaxValue, ui["last"].Bounds.Bottom);
        ui.Navigate("down");
        Assert.True(ui["center"].Focused);
        ui.Navigate("down");
        Assert.True(ui["last"].Focused);
        Assert.Throws<ArgumentException>(() => ui.Arrange(canvas)); // fixed mode keeps its validation
    }

    [Theory]
    [InlineData("scene", "3D")]
    [InlineData("winforms", "Legacy Windows")]
    [InlineData("mismatch", "base size")]
    public void RejectsUnsupportedWindowsBeforeLoading(string mode, string reason)
    {
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = "unused", Expansion = Expand,
            Window = new("sdl", (_, _, _) => throw new Exception())
            {
                Canvas = mode == "mismatch" ? new Size(320, 200) : Basis,
                RegistersScene = mode == "scene"
            },
            Load = _ => throw new Exception(),
            Play = (_, _) => throw new Exception(),
            Inspect = (_, _) => throw new Exception()
        };
        var error = new StringWriter();
        string[] args = mode == "winforms" ? ["play", "--renderer", mode] : ["play"];
        Assert.Equal(2, cli.Run(args, new StringWriter(), error));
        Assert.Contains(reason, error.ToString());
    }

    [Fact]
    public void ExpansionWithoutUiSuppliesTheDrawingSizeAndFixedGamesRejectNewFlags()
    {
        GameCli<Demo, Input> Cli(CanvasExpansion? expansion) => new()
        {
            DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter/level.json"),
            Expansion = expansion, Inspect = (game, id) => game.Snapshot(id),
            Load = file => new Demo(File.ReadAllText(file)),
            DrawFrame = (_, frame) => frame.Begin(frame.CanvasSize.Width, frame.CanvasSize.Height)
        };
        var output = new StringWriter();
        string[] args = ["frame", "--size", "2800x900"];
        Assert.Equal(0, Cli(new CanvasExpansion(Basis, new Size(1000, 600))).Run(args, output, new StringWriter()));
        var row = System.Text.Json.Nodes.JsonNode.Parse(output.ToString())!;
        Assert.Equal(2800, (int)row["window"]!["width"]!);
        Assert.Equal(1000, (int)row["width"]!);
        foreach (string command in new[] { "frame", "verify" })
        {
            var error = new StringWriter();
            Assert.Equal(2, Cli(null).Run([command, "--size", "2800x900"], output, error));
            Assert.Contains("Invalid option", error.ToString());
        }
    }

    [Theory]
    [InlineData("fixed", 3)]
    [InlineData("fixedHeight", 3)]
    [InlineData("adaptive", 0)]
    [InlineData("legacy", 0)]
    public void ValidateTriesBothExpansionAxesWithoutAWindow(string mode, int expected)
    {
        var sizes = new List<Size>();
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter/level.json"),
            Expansion = mode == "legacy" ? null : Expand,
            Load = file => new Demo(File.ReadAllText(file)), Inspect = (game, id) => game.Snapshot(id),
            DrawFrame = (_, frame) =>
            {
                var size = frame.CanvasSize;
                sizes.Add(size);
                frame.Begin(mode == "fixed" ? Basis.Width : size.Width,
                    mode == "adaptive" ? size.Height : Basis.Height);
            }
        };
        var error = new StringWriter();
        Assert.Equal(expected, cli.Run(["validate"], new StringWriter(), error));
        if (mode == "legacy") Assert.Empty(sizes);
        else if (mode == "adaptive")
        {
            Assert.Equal(2, sizes.Count);
            Assert.Contains(sizes, s => s.Width > Basis.Width);
            Assert.Contains(sizes, s => s.Height > Basis.Height);
        }
        else
        {
            Assert.Contains("800x450", error.ToString());
            Assert.Contains($"expected {sizes[^1].Width}x{sizes[^1].Height}", error.ToString());
        }
    }

    [Fact]
    public void SteadyViewAndHitTestingAllocateNothing() => AllocationCheck.Zero(() =>
    {
        var frame = new Frame2D();
        var layout = Buttons();
        void Tick()
        {
            var view = Expand.Fit(new(2560, 1080));
            frame.View = view;
            layout.Arrange(frame.CanvasSize);
            layout.Hover(view.Pointer(new(640, 270), new(1280, 540)));
            frame.Begin(frame.CanvasSize.Width, frame.CanvasSize.Height);
            frame.End();
        }
        for (int i = 0; i < 100; ++i) Tick();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; ++i) Tick();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }, log.WriteLine);
}
