using Engine.Cli;
using Engine.Rendering;
using Starter;

namespace Engine.Tests;

public sealed class UiTypographyTests
{
    [Fact]
    public void StyleFlowsToButtonCopiesAndUnstyledTextKeepsItsDefaults()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"root","children":[
              {"kind":"text","name":"label","height":20},
              {"kind":"list","name":"bag","axis":"vertical","itemSize":20,
                "item":{"kind":"button","name":"use","font":"Label","fontSize":14.5,
                        "bold":false,"align":"end","wrap":false}}]}}
            """);
        ui.Set("label", "Label");
        ui.BindList("bag", new UiKeys(["a"]), row => row.Set("use", "GO"));
        ui.Arrange(new(120, 60));
        var frame = new Frame2D();
        frame.Begin(120, 60);
        ui.Draw(frame);
        frame.End();
        var captions = Enumerable.Range(0, frame.Count).Select(i => frame[i].Text).OfType<Lettering>().ToArray();
        Assert.Equal(new Lettering("Label", "Segoe UI", 13, false, Alignment.Center, false), captions[0]);
        Assert.Equal("Label", captions[1].Font);
        Assert.Equal(14.5f, captions[1].Size);
        Assert.False(captions[1].Bold);
        Assert.Equal(Alignment.Far, captions[1].Align);
    }

    [Fact]
    public void TypographyReportsEveryInvalidField()
    {
        var ex = Assert.Throws<UiLayoutException>(() => UiLayout.Parse("""
            {"format":1,"root":{"kind":"text","name":"title","font":" ","fontSize":0,
              "bold":1,"align":"side","wrap":"true"}}
            """));
        foreach (string key in new[] { "font", "fontSize", "bold", "align", "wrap" })
            Assert.Contains(ex.Errors, e => e.Path == "$.root." + key);
    }

    private sealed class CountingFonts : ITextMeasurer
    {
        public int Calls;
        public TextMetrics Measure(Lettering text, System.Drawing.Size box, bool wrap)
        {
            Calls++;
            return TextBreaker.Measure(text.Value, box, wrap, 0, 8, _ => 5);
        }
        public void Dispose() { }
    }

    [Fact]
    public void LegacyDrawIsLazyAndWrappedCacheTracksTextAndBox()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"panel","children":[
              {"kind":"text","name":"legacy"},
              {"kind":"text","name":"note","font":"Display","wrap":true}]}}
            """);
        var fonts = new CountingFonts();
        int opened = 0;
        ui.OpenFonts = () => { opened++; return fonts; };
        ui.CustomPaint = true;
        Assert.Equal("customLayout", ui.Source(ui["note"]));
        Assert.Equal("customDefaults", ui.Source(ui["legacy"]));
        var frame = new Frame2D();
        void Draw(int width)
        {
            ui.Arrange(new(width, 50));
            frame.Begin(width, 50);
            ui.Draw(frame);
            frame.End();
        }
        ui.Set("legacy", "Unwrapped text");
        Draw(20);
        Assert.Equal(0, opened);
        ui.Set("note", "AB C");
        Draw(10);
        Assert.Equal("AB\nC", frame[frame.Count - 1].Text!.Value);
        var cached = ui.Measure(ui["note"]);
        ui.Set("note", new string("AB C".ToCharArray()));
        Draw(10);
        Assert.Same(cached, ui.Measure(ui["note"]));
        Assert.Equal(1, fonts.Calls);
        Draw(20);
        Assert.Equal("AB C", frame[frame.Count - 1].Text!.Value);
        ui.Set("note", "longer");
        Draw(20);
        Assert.Equal(3, fonts.Calls);
        Assert.Equal(1, opened);
        ui.CloseFonts();
    }

    [Fact]
    public void MissingMeasurerKeepsQueriesButFailsOverflowAndVerification()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(dir.FullName, "ui.json");
            string checks = Path.Combine(dir.FullName, "checks.json");
            File.WriteAllText(file, """
                {"format":1,"root":{"kind":"text","name":"title","wrap":true,"fontSize":16}}
                """);
            File.WriteAllText(checks, """[{"tick":0,"frame":[{"name":"title","textFits":true}]}]""");
            var cli = new GameCli<Demo, Input>
            {
                DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter/level.json"),
                Load = path => new Demo(File.ReadAllText(path)), Inspect = (_, _) => new { },
                Ui = new(file, new(60, 60), (_, u) => u.Set("title", "Hello world"), (_, input) => input)
            };
            string Run(int code, params string[] args)
            {
                using var output = new StringWriter();
                using var error = new StringWriter();
                int actual = cli.Run(args, output, error);
                Assert.True(actual == code, $"{actual} {error} {output}");
                return output.ToString();
            }
            Assert.Contains("Offscreen.Command", Run(0, "ui"));
            Assert.Contains("Offscreen.Command", Run(0, "frame"));
            Assert.Contains("Offscreen.Command", Run(1, "ui", "--overflow", "true"));
            Assert.Contains("Offscreen.Command", Run(1, "verify", "--checks", checks));
        }
        finally { dir.Delete(true); }
    }
}
