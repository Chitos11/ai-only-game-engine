using System.Drawing;
using Engine.Cli;
using Engine.Controls;
using Engine.Rendering;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class UiTests(ITestOutputHelper log)
{
    private static UiLayout Layout(string nodes, string root = """
        "kind":"box"
        """) => UiLayout.Parse($$"""
        {"format":1,"root":{"name":"root",{{root}},"children":[{{nodes}}]} }
        """);

    [Fact]
    public void AnchorsUsePaddedAreaThenOffsets()
    {
        string[] names = ["topLeft","top","topRight","left","center","right","bottomLeft","bottom","bottomRight"];
        var ui = Layout(string.Join(",", names.Select(name => $$"""
            {"name":"{{name}}","kind":"text","width":10,"height":8,"x":2,"y":-1,"anchor":"{{name}}"}
            """)), """ "kind":"box","padding":3 """);
        ui.Arrange(new(100, 60));
        for (int i = 0; i < names.Length; ++i)
            Assert.Equal(new Rectangle(5 + i % 3 * 42, 2 + i / 3 * 23, 10, 8), ui[names[i]].Bounds);
    }

    [Fact]
    public void StacksShareLeftoversSkipHiddenAndClampWhenCrowded()
    {
        var ui = Layout("""
            {"name":"title","kind":"text","height":"25%"},
            {"name":"hidden","kind":"button","height":50},
            {"name":"row","kind":"stack","axis":"horizontal","gap":3,"children":[
                {"name":"a","kind":"button","width":16},
                {"name":"b","kind":"button","width":"fill","height":10,"anchor":"center"},
                {"name":"c","kind":"button"}]},
            {"name":"bottom","kind":"text","height":12}
            """, """ "kind":"stack","axis":"vertical","gap":4,"padding":5 """);
        ui.Set("hidden", visible: false);
        ui.Arrange(new(101,90));
        Assert.Equal(new Rectangle(5,5,91,20), ui["title"].Bounds);
        Assert.Equal(new Rectangle(5,29,16,40), ui["a"].Bounds);
        Assert.Equal(new Rectangle(24,44,35,10), ui["b"].Bounds);
        Assert.Equal(new Rectangle(62,29,34,40), ui["c"].Bounds);
        Assert.Equal(new Rectangle(5,73,91,12), ui["bottom"].Bounds);
        ui.Arrange(new(30,90));
        Assert.Equal(16, ui["a"].Bounds.Width);
        Assert.Equal(0, ui["b"].Bounds.Width);
        Assert.Equal("offscreen", ui["c"].Reason);
        ui.Arrange(new(7,7));
        Assert.Equal(0, ui["row"].Bounds.Height);
        Assert.Equal(0, ui["row"].Bounds.Width);
        var right = Layout("""{"name":"a","kind":"button","width":"33.3%"}""",
            """ "kind":"stack","axis":"horizontal","align":"end" """);
        right.Arrange(new(101,90));
        Assert.Equal(68, right["a"].Bounds.X);
    }

    [Fact]
    public void DiagnosticsAccumulateAcrossSiblingsAndReferences()
    {
        var e = Assert.Throws<UiLayoutException>(() => Layout("""
            {"name":"first","kind":"slider","width":-1},
            {"name":"first","height":1e500},
            {"name":"go","kind":"button","next":{"down":"missing"},"typo":0},
            {"kind":"text","x":2,"x":3}
            """));
        foreach (string path in new[] { "0].kind","0].width","1].name","1].height","1].kind",
                     "2].next.down","2].typo","3].name","3].x" })
            Assert.Contains(e.Errors, v => v.Path == "$.root.children[" + path);
        Assert.Contains(e.Errors, v => v.Name == "go" && v.Path.EndsWith(".down", StringComparison.Ordinal));
        var ui = Layout("""{"kind":"button","name":"upgrade"}""");
        Assert.Contains("upgrade", Assert.Throws<ArgumentException>(() => ui.Set("upgraed")).Message);
    }

    [Fact]
    public void CanceledPointersCannotReappearAndClicksQueueAcrossTicks()
    {
        var ui = Layout("""
            {"name":"a","kind":"button","width":10},
            {"name":"b","kind":"button","width":10,"x":10}
            """);
        var a = new PointF(9, 0);
        var b = new PointF(10, 0);
        void Arrange(bool visible = true, bool enabled = true)
        {
            ui.Set("a", visible: visible, enabled: enabled);
            ui.Arrange(new(30,10));
        }
        Arrange();
        ui.PointerDown(null); ui.PointerUp(a);
        ui.PointerDown(a); ui.PointerUp(null);
        ui.PointerDown(a); ui.PointerUp(b);
        ui.PointerDown(a); ui.Cancel(); ui.PointerUp(a);
        ui.PointerDown(a); Arrange(false); Arrange(); ui.PointerUp(a);
        ui.PointerDown(a); Arrange(enabled: false); Arrange(); ui.PointerUp(a);
        Assert.Null(ui.TakePress());
        ui.PointerDown(a); ui.PointerUp(a);
        ui.PointerDown(b); ui.PointerUp(b);
        Arrange();
        Assert.Equal("a", ui.TakePress()?.Name);
        Assert.Equal("b", ui.TakePress()?.Name);
        Assert.Null(ui.TakePress());
        ui.PointerDown(a); ui.PointerUp(a); ui.Cancel();
        Assert.Null(ui.TakePress());
    }

    [Fact]
    public void FrontButtonsOccludeEvenWhenDisabledAndBlockersAreModal()
    {
        var ui = Layout("""
            {"name":"base","kind":"button"},
            {"name":"left","kind":"button","width":40},
            {"name":"right","kind":"button","width":60,"x":40},
            {"name":"modal","kind":"box","blocks":true,"width":20,"children":[
                {"name":"ok","kind":"button"}]}
            """);
        ui.Set("modal",visible:false);
        ui.Set("left",enabled:false);
        ui.Arrange(new(100,40));
        Assert.Equal("covered",ui["base"].Reason);
        Assert.Null(ui.HitTest(new(30,5)));
        Assert.Equal("right",ui.HitTest(new(55,5))?.Name);
        Assert.True(ui["right"].Focused);
        ui.Confirm();
        ui.Set("modal");
        ui.Arrange(new(100,40));
        Assert.Null(ui.TakePress());
        Assert.True(ui["ok"].Focused);
        Assert.Equal("blocked",ui["right"].Reason);
        Assert.Null(ui.HitTest(new(55,5)));
        ui.Set("modal",visible:false);
        ui.Set("right",visible:false);
        ui.Arrange(new(100,40));
        Assert.True(ui["base"].Focused);
        Assert.Equal("base",ui.HitTest(new(55,5))?.Name);
    }

    [Fact]
    public void DirectionUsesCentersFileOrderAndExplicitLinks()
    {
        var ui = Layout("""
            {"name":"a","kind":"button","width":20,"height":20,"next":{"down":"d"}},
            {"name":"b","kind":"button","width":10,"height":10,"x":30},
            {"name":"c","kind":"button","width":10,"height":10,"x":30,"y":10},
            {"name":"d","kind":"button","width":10,"height":10,"x":30,"y":30},
            {"name":"e","kind":"button","width":20,"height":20,"y":25}
            """);
        ui.Arrange(new(60,60));
        ui.Navigate("right");
        Assert.True(ui["b"].Focused);
        ui.Navigate("right");
        Assert.True(ui["b"].Focused);
        ui.Navigate("left");
        ui.Navigate("down");
        Assert.True(ui["d"].Focused);
        ui.Navigate("up");
        Assert.True(ui["c"].Focused);
        ui.Set("c",visible:false);
        ui.Set("b",enabled:false);
        ui.Arrange(new(60,60));
        Assert.True(ui["d"].Focused);
        ui.Navigate("up");
        ui.Confirm();
        Assert.Equal("a", ui.TakePress()?.Name);
        ui.Navigate("right");
        Assert.True(ui["d"].Focused);
    }

    private static UiLayout Upgrades()
    {
        var ui = Layout("""
            {"name":"list","kind":"stack","axis":"vertical","children":[
                {"name":"up1","kind":"button"},{"name":"up2","kind":"button"},
                {"name":"up3","kind":"button"},{"name":"up4","kind":"button"},
                {"name":"up5","kind":"button"}]},
            {"name":"dialog","kind":"stack","axis":"vertical","blocks":true,"children":[
                {"name":"buy","kind":"button"},{"name":"cancel","kind":"button"}]},
            {"name":"details","kind":"box","blocks":true,"children":[{"name":"back","kind":"button"}]}
            """);
        ui.Set("dialog", visible: false);
        ui.Set("details", visible: false);
        ui.Arrange(new(100, 100));
        for (int i = 0; i < 3; ++i) ui.Navigate("down");
        Assert.True(ui["up4"].Focused);
        return ui;
    }

    [Fact]
    public void DisablingAnUpgradeKeepsItsOutlineAndCannotRedirectConfirm()
    {
        var ui = Upgrades();
        ui.Confirm();
        Assert.Equal("up4", ui.TakePress()?.Name);
        ui.Set("up4", enabled: false);
        ui.Arrange(new(100, 100));
        ui.Confirm();
        Assert.Null(ui.TakePress());
        Assert.True(ui["up4"].Focused);
        var frame = new Frame2D();
        frame.Begin(100, 100);
        ui.Draw(frame);
        frame.End();
        Assert.Contains(Enumerable.Range(0, frame.Count).Select(i => frame[i]),
            c => c.Name == "up4" && c.Kind == Shape.Rectangle && c.Stroke > 0);
        ui.Set("up4");
        ui.Arrange(new(100, 100));
        ui.Confirm();
        Assert.Equal("up4", ui.TakePress()?.Name);

        ui.Set("up4", enabled: false);
        ui.Arrange(new(100, 100));
        ui.Navigate("up");
        Assert.True(ui["up3"].Focused);
        ui.Navigate("down");
        Assert.True(ui["up5"].Focused);
    }

    [Fact]
    public void ClosingDialogsRestoresEachPriorFocusEvenWhenDisabled()
    {
        var ui = Upgrades();
        ui.Set("up4", enabled: false);
        ui.Arrange(new(100, 100));
        ui.Set("dialog");
        ui.Arrange(new(100, 100));
        Assert.False(ui["up4"].Focused);
        Assert.True(ui["buy"].Focused);
        ui.Navigate("down");
        Assert.True(ui["cancel"].Focused);
        ui.Set("details");
        ui.Arrange(new(100, 100));
        ui.Arrange(new(100, 100));
        Assert.True(ui["back"].Focused);
        ui.Set("details", visible: false);
        ui.Arrange(new(100, 100));
        Assert.True(ui["cancel"].Focused);
        ui.Set("dialog", visible: false);
        ui.Arrange(new(100, 100));
        Assert.True(ui["up4"].Focused);
        ui.Confirm();
        Assert.Null(ui.TakePress());
    }

    [Fact]
    public void RestoreTheOpenerWhenBothDialogsCloseAtOnce()
    {
        var ui = Upgrades();
        ui.Set("dialog");
        ui.Arrange(new(100, 100));
        ui.Set("details");
        ui.Arrange(new(100, 100));
        ui.Set("dialog", visible: false);
        ui.Set("details", visible: false);
        ui.Arrange(new(100, 100));
        ui.Confirm();
        Assert.Equal("up4", ui.TakePress()?.Name);
    }

    [Fact]
    public void HiddenOpenerFallsForwardThenBackInFileOrder()
    {
        var ui = Upgrades();
        ui.Set("dialog");
        ui.Arrange(new(100, 100));
        ui.Set("up4", visible: false);
        ui.Set("dialog", visible: false);
        ui.Arrange(new(100, 100));
        Assert.True(ui["up5"].Focused);
        ui.Set("up5", visible: false);
        ui.Set("up3", enabled: false);
        ui.Arrange(new(100, 100));
        Assert.True(ui["up2"].Focused);
        ui.Set("list", visible: false);
        ui.Arrange(new(100, 100));
        Assert.DoesNotContain(ui.Elements, item => item.Focused);
        ui.Confirm();
        Assert.Null(ui.TakePress());
    }

    [Fact]
    public void PadBindingsMergeInputAndOnlyConsumeOneActivationPerTick()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var game = new Demo(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter/level.json")));
            string path = Path.Combine(folder, "ui.json");
            File.WriteAllText(path, """
                {"format":1,"root":{"kind":"stack","axis":"horizontal","name":"bar","children":[
                    {"name":"sound","kind":"button"}, {"name":"move","kind":"button"}]}}
                """);
            string controls = Path.Combine(folder,"input.json");
            File.WriteAllText(controls, """
                {"format":1,"buttons":{"up":["Pad.Up"],"down":["Pad.Down"],"left":["Pad.Left"],
                    "right":["Pad.Right"],"choose":["Pad.A"]}}
                """);
            var state = new ControlState(InputBindings.Read(controls));
            var ui = new UiSession<Demo, Input>(new(path, new(100, 40),
                (_, layout) => layout.Set("sound", windowOnly: true),
                (name, input) => name == "move" ? input with { Right = !input.Right } : throw new InvalidOperationException())
            { Actions = new(Confirm: "choose") });
            ui.Actions.Validate(state);
            string before = ui.Inspect(game);
            var window = new List<string>();
            ui.Layout.PointerDown(new(10,10));
            ui.Layout.PointerUp(new(10,10));
            state.Update(new HashSet<string> { "Pad.Right", "Pad.A" });
            Assert.True(ui.Tick(game, state, new(true), window.Add).Right);
            Assert.Equal(["sound"], window);
            state.Update(new HashSet<string> { "Pad.Right", "Pad.A" });
            Assert.False(ui.Tick(game, state, new(true), window.Add).Right);
            Assert.True(ui.Tick(game, state, new(true), window.Add).Right);
            Assert.Equal(before, game.StateHash());

            var bad = new UiSession<Demo, Input>(new(path, new(100, 40),
                (g, _) => g.Step(default), (_, input) => input));
            Assert.Throws<InvalidDataException>(() => bad.Inspect(game));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void MeasureUnchangedLayoutAndHitTest() => AllocationCheck.Zero(LayoutBytes, log.WriteLine);

    private long LayoutBytes()
    {
        var ui = Layout(string.Join(",", Enumerable.Range(0,199).Select(i =>
            $$"""{"name":"b{{i}}","kind":"button"}""")), """ "kind":"stack","axis":"vertical" """);
        void Tick()
        {
            ui.Arrange(new(800,1000));
            ui.Hover(new(42,42));
            if (ui.HitTest(new(42,42)) == null) throw new InvalidOperationException();
        }
        for (int i = 0; i < 30; ++i) Tick();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 500; ++i) Tick();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        log.WriteLine($"200 elements, 500 ticks: {bytes} B total, {bytes / 500.0} B/tick");
        return bytes;
    }
}
