using System.Diagnostics;
using System.Drawing;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Controls;
using Starter;
using Engine.Rendering;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class UiListTests(ITestOutputHelper log)
{
    private static UiLayout Layout(string axis = "vertical", int size = 10, int gap = 2, int pad = 2,
        string before = "", string after = "", string item = """{"kind":"button","name":"use"}""") =>
        UiLayout.Parse($$"""
        {"format":1,"root":{"kind":"box","name":"root","children":[{{before}}
          {"kind":"list","name":"bag","axis":"{{axis}}","itemSize":{{size}},
           "padding":{{pad}},"gap":{{gap}},"item":{{item}}}{{after}}]} }
        """);

    [Theory]
    [InlineData("vertical", 0, 38, 0)]
    [InlineData("vertical", 1, 38, 1)]
    [InlineData("vertical", 2, 38, 2)]
    [InlineData("vertical", 3, 38, 3)]
    [InlineData("vertical", 50, 38, 3)]
    [InlineData("vertical", 50, 39, 3)]
    [InlineData("vertical", 50, 41, 4)]
    [InlineData("vertical", 50, 9, 1)]
    [InlineData("horizontal", 0, 38, 0)]
    [InlineData("horizontal", 1, 38, 1)]
    [InlineData("horizontal", 2, 38, 2)]
    [InlineData("horizontal", 3, 38, 3)]
    [InlineData("horizontal", 50, 38, 3)]
    [InlineData("horizontal", 50, 9, 1)]
    public void OnlyIntersectingSlotsExist(string axis, int count, int extent, int expected)
    {
        var ui = Layout(axis);
        bool horizontal = axis == "horizontal";
        ui.BindList("bag", Keys(count), Bind);
        ui.Arrange(horizontal ? new(extent, 20) : new(20, extent));
        Assert.Equal(2 + expected, ui.Elements.Count);
        for (int i = 0; i < expected; i++)
        {
            var button = ui[$"bag/{i}/use"];
            Assert.Equal(i.ToString(), button.Text);
            Assert.Equal(horizontal ? new Rectangle(2 + 12 * i, 2, 10, 16)
                : new Rectangle(2, 2 + 12 * i, 16, 10), button.Bounds);
            Assert.True(button.CanPress);
        }
        if (count > expected)
        {
            Assert.Equal("scrolledOut", ui[$"bag/{count - 1}/use"].Reason);
            ui.Scroll("bag", int.MaxValue);
            var last = ui[$"bag/{count - 1}/use"];
            Assert.Equal(extent - 2, horizontal ? last.Bounds.Right : last.Bounds.Bottom);
            Assert.Same(last, ui.HitTest(horizontal ? new(extent - 3, 3) : new(3, extent - 3)));
            Assert.Null(ui.HitTest(horizontal ? new(extent - 2, 3) : new(3, extent - 2)));
            ui.Scroll("bag", int.MinValue);
            Assert.Equal(2, horizontal ? ui["bag/0/use"].Bounds.Left : ui["bag/0/use"].Bounds.Top);
        }
    }

    [Fact]
    public void BadTemplatesExplainTheUnsupportedShape()
    {
        var variable = Assert.Throws<UiLayoutException>(() => Layout(size: 0));
        Assert.Contains(variable.Errors, e => e.Path.EndsWith(".itemSize") && e.Message.Contains("fixed"));
        var nested = Assert.Throws<UiLayoutException>(() => Layout(item: """
            {"kind":"box","name":"row","children":[{"kind":"list","name":"inner"}]}
            """));
        Assert.Contains(nested.Errors, e => e.Message.Contains("Nested"));
    }

    [Fact]
    public void KeysHaveDistinctEscapedNamesAndPositionalErrors()
    {
        Assert.Contains("[1]", Assert.Throws<ArgumentException>(() => new UiKeys(["ok", " "])).Message);
        var duplicate = Assert.Throws<ArgumentException>(() => new UiKeys(["x", "y", "x"]));
        Assert.Contains("[0]", duplicate.Message);
        Assert.Contains("[2]", duplicate.Message);
        var ui = Layout(item: """{"kind":"button","name":"a/b"}""");
        string[] keys = ["a/b", "a%2Fb", "눈"];
        ui.BindList("bag", new UiKeys(keys), static row => row.Set("a/b", row.Key));
        ui.Arrange(new(80, 40));
        foreach (string key in keys)
            Assert.Equal(key, ui[UiLayout.ItemName("bag", key, "a/b")].Text);
        Assert.Equal("bag/a%2Fb/a%2Fb", UiLayout.ItemName("bag", "a/b", "a/b"));
        Assert.NotEqual(UiLayout.ItemName("a/b","c","d"), UiLayout.ItemName("a","b/c","d"));
    }

    private static UiKeys Keys(int n) => new(Enumerable.Range(0, n).Select(i => i.ToString()));
    private static void Bind(UiRow row) => row.Set("use", row.Key);

    [Fact]
    public void EveryVisiblePixelAgreesWithCanPress()
    {
        var rng = new Random(4513);
        for (int iteration = 0; iteration < 600; iteration++)
        {
            string Outside(string name) => $$"""
                {"kind":"button","name":"{{name}}","x":{{rng.Next(-8,18)}},"y":{{rng.Next(-8,18)}},
                "width":{{rng.Next(1,22)}},"height":{{rng.Next(1,22)}}}
                """;
            int pad = rng.Next(1, 6);
            var ui = Layout(iteration % 2 == 0 ? "horizontal" : "vertical", rng.Next(1, 24), rng.Next(4),
                pad, Outside("behind") + ",", "," + Outside("front"));
            ui.BindList("bag", Keys(20), static r => r.Set("use", enabled: r.Index % 3 != 1));
            ui.Set("front", enabled: iteration % 3 != 0);
            ui.Arrange(new(24, 20));
            ui.Scroll("bag", rng.Next(100));
            var hits = new HashSet<string>();
            for (int y = 0; y < 20; ++y)
                for (int x = 0; x < 24; ++x)
                {
                    UiElement? expected = null;
                    for (int i = ui.Elements.Count - 1; i >= 0; i--)
                    {
                        var e = ui.Elements[i];
                        if (e.Kind != "button" || !e.Bounds.Contains(x, y)) continue;
                        if (e.Name.StartsWith("bag/") &&
                            (x < pad || x >= 24 - pad || y < pad || y >= 20 - pad)) continue;
                        if (e.Enabled) expected = e;
                        break;
                    }
                    var hit = ui.HitTest(new(x, y));
                    Assert.Same(expected, hit);
                    if (hit != null) hits.Add(hit.Name);
                }
            foreach (var item in ui.Elements) Assert.Equal(hits.Contains(item.Name), item.CanPress);
        }
    }

    [Fact]
    public void DrawingClipsEvenCustomPaintAndShowsScrollPosition()
    {
        var ui = Layout();
        ui.BindList("bag", Keys(20), Bind);
        ui.Arrange(new(22, 20));
        ui.Scroll("bag", 3);
        var frame = new Frame2D();
        frame.Begin(22, 20);
        ui.Draw(frame, (f, item) =>
        {
            if (item.Kind != "button") return false;
            f.Rectangle(new(0, 0, 22, 20), Color.Red);
            return true;
        });
        frame.End();
        var commands = Enumerable.Range(0, frame.Count).Select(i => frame[i]).ToArray();
        Assert.Equal(new RectangleF(2, 2, 18, 7), commands.Single(c => c.Name == "bag/0/use").Layer?.Clip);
        Assert.Equal(new RectangleF(2, 11, 18, 7), commands.Single(c => c.Name == "bag/1/use").Layer?.Clip);
        Assert.Contains(commands, c => c.Name == "bag" && c.Box.Width == 3 && c.Box.Height < 16);
    }

    [Fact]
    public void WorkAndAllocationsDependOnVisibleRows()
    {
        (int, int, int) Measure(int count)
        {
            (int, int, int) stats = default;
            AllocationCheck.Zero(() =>
            {
                var ui = Layout();
                var keys = Keys(count);
                var frame = new Frame2D();
                int calls = 0;
                void Row(UiRow r) { calls++; Bind(r); }
                Action<UiRow> bind = Row;
                void Tick()
                {
                    calls = 0;
                    ui.ResetBindings();
                    ui.BindList("bag", keys, bind);
                    ui.Arrange(new(96, 120));
                    ui.Hover(new(45, 7));
                    frame.Begin(96, 120);
                    ui.Draw(frame);
                    frame.End();
                }
                for (int i = 0; i < 100; i++) Tick();
                long start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 5000; i++) Tick();
                long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                var elapsed = Stopwatch.GetElapsedTime(start);
                stats = (ui.Elements.Count, ui.TargetChecks, calls);
                log.WriteLine($"{count} rows, 5000 ticks, {stats}, {elapsed.TotalMilliseconds:F2} ms, {allocated} B");
                return allocated;
            }, log.WriteLine);
            return stats;
        }
        var small = Measure(100);
        Assert.Equal(10, small.Item3);
        Assert.Equal(small, Measure(10_000));
    }

    [Fact]
    public void ChangingTheIndexKeepsTheLeadingKeyAtItsSubRowOffset()
    {
        var random = new Random(3011);
        var keys = Enumerable.Range(0, 70).Select(x => x.ToString()).ToList();
        var ui = Layout();
        void Arrange(int height)
        {
            ui.BindList("bag", new UiKeys(keys), Bind);
            ui.Arrange(new(60, height));
        }
        Arrange(39);
        ui.Scroll("bag", 30 * 12 + 4);
        for (int n = 0; n < 1000; n++)
        {
            var anchor = ui.Elements[2];
            int index = keys.IndexOf(anchor.Text);
            string expected = anchor.Text;
            int y = anchor.Bounds.Y;
            int height = random.Next(25, 49);
            switch (random.Next(6))
            {
                case 0: keys.Insert(random.Next(index + 1), $"new{n}"); break;
                case 1: keys.Insert(random.Next(index + 1, keys.Count + 1), $"new{n}"); break;
                case 2 when index > 0: keys.RemoveAt(random.Next(index)); break;
                case 3 when index + 1 < keys.Count: keys.RemoveAt(random.Next(index + 1, keys.Count)); break;
                case 4 when keys.Count > 12:
                    expected = keys[index + 1 < keys.Count ? index + 1 : index - 1];
                    keys.RemoveAt(index);
                    break;
                default: random.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(keys)); break;
            }
            if (keys.Count < 10) keys.Add($"extra{n}");
            Arrange(height);
            int top = keys.IndexOf(expected) * 12;
            int offset = Math.Clamp(top + 2 - y, 0, keys.Count * 12 - 2 - (height - 4));
            Assert.Equal(top + 2 - offset, ui[$"bag/{expected}/use"].Bounds.Y);
        }
    }

    [Fact]
    public void FocusFollowsKeysAndRemovalPrefersAnAdjacentButton()
    {
        var ui = Layout();
        void Show(params string[] keys)
        {
            ui.BindList("bag", new UiKeys(keys), Bind);
            ui.Arrange(new(70, 51));
        }
        Show("a", "b", "c", "d", "e");
        ui.Navigate("down");
        Show("new", "a", "c", "b", "d", "e");
        Assert.True(ui["bag/b/use"].Focused);
        Show("new", "a", "c", "d", "e");
        Assert.True(ui["bag/d/use"].Focused);
        Show();
        Assert.DoesNotContain(ui.Elements, x => x.Focused);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NavigationCrossesPagesAndCanExitAndReenter(bool horizontal)
    {
        string end = horizontal ? """ "x":35 """ : """ "y":35 """;
        var ui = Layout(horizontal ? "horizontal" : "vertical", after: $$"""
            ,{"name":"outside","kind":"button",{{end}},"width":10,"height":10}
            """);
        // The outer button is beyond the list in the direction of travel.
        ui["bag"].Width = new(32, null);
        ui["bag"].Height = new(32, null);
        ui.BindList("bag", Keys(50), static row => row.Set("use", row.Key, enabled: row.Index != 8));
        ui.Arrange(new(50, 50));
        var path = Enumerable.Range(0, 50).ToArray();
        foreach (int i in path)
        {
            Assert.True(ui[$"bag/{i}/use"].Focused);
            Assert.Equal(i != 8, ui[$"bag/{i}/use"].CanPress);
            ui.Navigate(horizontal ? "right" : "down");
        }
        Assert.True(ui["outside"].Focused);
        foreach (int i in path.Reverse())
        {
            ui.Navigate(horizontal ? "left" : "up");
            Assert.True(ui[$"bag/{i}/use"].Focused);
        }
    }

    [Fact]
    public void WheelTargetsOnlyThePointedUnblockedListAndHeldIdentityMatters()
    {
        var ui = Layout(after: """
            ,{"kind":"box","name":"dialog","blocks":true,"children":[{"kind":"button","name":"close"}]}
            """);
        ui.BindList("bag", Keys(20), Bind);
        ui.Set("dialog", visible: false);
        ui.Arrange(new(42, 38));
        ui.Wheel(new(50, 5), 0, -1);
        var point = new PointF(4, 17);
        ui.PointerDown(point);
        Assert.True(ui["bag/1/use"].Pressed);
        ui.Wheel(point, 0, -1);
        ui.PointerUp(point);
        Assert.Null(ui.TakePress());
        Assert.Same(ui["bag/2/use"], ui.HitTest(point));
        ui.PointerDown(point);
        ui.Wheel(point, 0, -1);
        ui.PointerUp(new(5, 7));
        Assert.Equal("bag/2/use", ui.TakePress()?.Name);
        ui.Set("dialog");
        ui.Arrange(new(42, 38));
        ui.Wheel(point, 0, -2);
        Assert.True(ui["close"].Focused);
        Assert.Equal("blocked", ui["bag/2/use"].Reason);
        ui.Set("dialog", visible: false);
        ui.Arrange(new(42, 38));
        Assert.True(ui["bag/2/use"].Focused);
        Assert.Equal(2, ui["bag/2/use"].Bounds.Top);
        ui.PointerDown(point);
        ui.Wheel(point, 0, -10);
        ui.PointerUp(point);
        Assert.Null(ui.TakePress());
    }

    [Fact]
    public void QueryRevealPressAndRecordAnEscapedKey()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string file = Path.Combine(dir, "ui.json"), tape = Path.Combine(dir, "record.json");
            File.WriteAllText(file, """
                {"format":1,"root":{"kind":"list","axis":"vertical","itemSize":14,"name":"bag",
                   "item":{"kind":"button","name":"pick"}}}
                """);
            var keys = new UiKeys(["a", "b", "c", "d", "slash/key"]);
            string name = "bag/slash%2Fkey/pick";
            var cli = new GameCli<Demo, Input>
            {
                DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter/level.json"),
                Inspect = (g, id) => g.Snapshot(id), Load = p => new Demo(File.ReadAllText(p)),
                Ui = new(file, new(120, 28), (_, ui) => ui.BindList("bag", keys, row => row.Set("pick", row.Key)),
                    (button, input) => input with { Right = button == name })
            };
            JsonNode Query(int code, params string[] args)
            {
                var output = new StringWriter();
                var error = new StringWriter();
                Assert.Equal(code, cli.Run(args, output, error));
                return JsonNode.Parse(output.ToString())!;
            }
            var first = Query(0, "ui");
            Assert.Equal(3, first["elements"]!.AsArray().Count);
            Assert.Equal(5, (int)first["lists"]![0]!["total"]!);
            Assert.Equal("a", (string?)first["lists"]![0]!["firstKey"]);
            Assert.Equal("b", (string?)first["lists"]![0]!["lastKey"]);
            Assert.Equal("scrolledOut", (string?)Query(0,"ui","--name",name)["elements"]![0]!["reason"]);
            var refused = Query(1, "ui", "--press", name, "--record", tape);
            Assert.Contains("--reveal", (string?)refused["hint"]);
            Assert.False(File.Exists(tape));
            var page = Query(0, "ui", "--reveal", name, "--name", name);
            Assert.Equal((string?)first["hash"], (string?)page["hash"]);
            Assert.Equal("slash/key", (string?)page["elements"]![0]!["text"]);
            var frame = Query(0, "frame", "--name", name, "--reveal", name);
            Assert.True(JsonNode.DeepEquals(page["elements"]![0]!["bounds"], frame["commands"]![0]!["bounds"]));
            var pressed = Query(0, "ui", "--reveal", name, "--press", name, "--record", tape);
            Assert.True((bool)pressed["input"]!["right"]!);
            Assert.Equal((string?)pressed["hash"], (string?)Query(0, "run", "--replay", tape)["hash"]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DPadMovesThroughOffPageItemsBeforeConfirming(bool disableMiddle)
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string file = Path.Combine(dir, "ui.json"), buttons = Path.Combine(dir, "buttons.json");
            File.WriteAllText(file, """
                {"format":1,"root":{"kind":"list","name":"bag","axis":"vertical","itemSize":20,
                 "item":{"kind":"button","name":"use"}}}
                """);
            File.WriteAllText(buttons, """
                {"format":1,"buttons":{"up":["Pad.Up"],"down":["Pad.Down"],"left":["Pad.Left"],
                  "right":["Pad.Right"],"confirm":["Pad.A"]}}
                """);
            var state = new ControlState(InputBindings.Read(buttons));
            var game = new Demo(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter/level.json")));
            var keys = Keys(5);
            var ui = new UiSession<Demo, Input>(new(file, new(100, 20), (_, u) =>
                u.BindList("bag", keys, r => r.Set("use", r.Key, enabled: !disableMiddle || r.Index == 4)),
                (button, input) => input with { Right = button == "bag/4/use" }));
            var hash = ui.Inspect(game);
            for (int i = 0; i < 4; i++)
            {
                Assert.True(ui.Layout[$"bag/{i}/use"].Focused);
                if (disableMiddle)
                {
                    state.Update(new HashSet<string> { "Pad.A" });
                    Assert.Equal(default, ui.Tick(game, state, default, null));
                    state.Update(new HashSet<string>());
                }
                state.Update(new HashSet<string> { "Pad.Down" });
                ui.Tick(game, state, default, null);
                state.Update(new HashSet<string>());
            }
            state.Update(new HashSet<string> { "Pad.A" });
            Assert.True(ui.Tick(game, state, default, null).Right);
            Assert.Equal(hash, game.StateHash());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void RevealingATallRowScrollsFarEnoughToReachItsButton()
    {
        var ui = Layout(size: 100, item: """
            {"kind":"box","name":"row","children":[
                {"kind":"button","name":"use","height":12,"anchor":"bottom"}]}
            """);
        ui.BindList("bag", Keys(5), Bind);
        ui.Arrange(new(44, 24));
        ui.Reveal("bag/2/use");
        Assert.Same(ui["bag/2/use"], ui.HitTest(new(10, 18)));
        ui.Navigate("down");
        Assert.True(ui["bag/3/use"].Focused);
        Assert.True(ui["bag/3/use"].CanPress);
    }

    [Fact]
    public void RemovedFocusUsesAnOldNeighbourEvenIfTheReplacementWasInserted()
    {
        var ui = Layout();
        ui.BindList("bag", new UiKeys(["a","b","c","d"]), Bind);
        ui.Arrange(new(80, 58));
        ui.Navigate("down");
        ui.BindList("bag", new UiKeys(["a","new","d","c"]), Bind);
        ui.Arrange(new(80, 58));
        Assert.True(ui["bag/c/use"].Focused);
    }

    [Fact]
    public void AnInitiallyDisabledPageDoesNotTrapTheKeyboard()
    {
        var ui = Layout();
        ui.BindList("bag", Keys(20), row => row.Set("use", enabled: row.Index >= 4));
        ui.Arrange(new(34, 26));
        for (int i = 0; i < 4; i++)
        {
            Assert.True(ui[$"bag/{i}/use"].Focused);
            ui.Navigate("down");
        }
        Assert.True(ui["bag/4/use"].Focused);
    }

    [Fact]
    public void UnavailableRowsKeepTheirReasonAndNeverRecordAPress()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string file = Path.Combine(dir, "ui.json"), tape = Path.Combine(dir, "sale.json");
            File.WriteAllText(file, """
                {"format":1,"root":{"kind":"list","axis":"vertical","itemSize":20,"name":"bag",
                  "item":{"kind":"box","name":"row","children":[
                    {"kind":"box","name":"panel","children":[{"kind":"button","name":"buy"}]}]}}}
                """);
            var keys = Keys(50);
            var random = new Random(183);
            string[] fields = ["row", "panel", "buy"];
            var flags = Enumerable.Range(0, keys.Count).Select(_ => fields.Select(_ =>
                (Show: random.Next(4) != 0, Enable: random.Next(4) != 0)).ToArray()).ToArray();
            var cli = new GameCli<Demo, Input>
            {
                DefaultScene = Path.Combine(AppContext.BaseDirectory, "starter/level.json"),
                Inspect = (g, id) => g.Snapshot(id), Load = p => new Demo(File.ReadAllText(p)),
                Ui = new(file, new(100, 20), (_, ui) => ui.BindList("bag", keys, row =>
                {
                    for (int i = 0; i < fields.Length; i++)
                    {
                        var flag = flags[row.Index][i];
                        row.Set(fields[i], visible: flag.Show, enabled: flag.Enable);
                    }
                }), (_, input) => input)
            };
            JsonNode Query(int code, params string[] args)
            {
                var output = new StringWriter();
                Assert.Equal(code, cli.Run(args, output, new StringWriter()));
                return JsonNode.Parse(output.ToString())!;
            }

            for (int i = 0; i < keys.Count; i++)
            {
                string name = $"bag/{i}/buy";
                bool enabled = flags[i].All(f => f.Enable);
                string? reason = flags[i].Any(f => !f.Show) ? "hidden" : !enabled ? "disabled" : null;
                foreach (bool reveal in new[] { false, true })
                {
                    string page = reveal ? name : $"bag/{(i + 1) % keys.Count}/buy";
                    var button = Query(0, "ui", "--reveal", page, "--name", name)["elements"]![0]!;
                    Assert.Equal(enabled, (bool)button["enabled"]!);
                    Assert.Equal(reason ?? (reveal ? null : "scrolledOut"), (string?)button["reason"]);
                    if (reason == null) continue;
                    var rejected = Query(1, "ui", "--reveal", page, "--press", name, "--record", tape);
                    Assert.Equal(reason, (string?)rejected["reason"]);
                    Assert.Null(rejected["hint"]);
                    Assert.False(File.Exists(tape));
                }
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ListAndAncestorFlagsApplyToNamedOffPageButtons()
    {
        var ui = Layout();
        ui.BindList("bag", Keys(10), Bind);
        ui.Set("root", enabled: false);
        ui.Arrange(new(40, 14));
        Assert.False(ui["bag/9/use"].Enabled);
        Assert.Equal("disabled", ui["bag/9/use"].Reason);
        ui.Set("bag", visible: false);
        ui.Arrange(new(40, 14));
        Assert.False(ui["bag/9/use"].Enabled);
        Assert.Equal("hidden", ui["bag/9/use"].Reason);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void DisabledRowsCanBeBrowsedButNotActivated(int enabled)
    {
        var ui = Layout(after: """
            ,{"kind":"button","name":"skip","width":10,"height":10,"y":34},
             {"kind":"button","name":"exit","width":10,"height":10,"y":46}
            """);
        ui["bag"].Height = new(30, null);
        ui.Set("skip", enabled: false);
        ui.BindList("bag", Keys(50), row => row.Set("use", enabled: row.Index < enabled));
        ui.Arrange(new(60, 60));
        for (int i = 0; i < 50; i++)
        {
            var item = ui[$"bag/{i}/use"];
            Assert.True(item.Focused);
            Assert.Equal(i < enabled, item.CanPress);
            ui.Confirm();
            Assert.Same(i < enabled ? item : null, ui.TakePress());
            ui.Navigate("down");
        }
        Assert.True(ui["exit"].Focused);
        ui.Navigate("up");
        Assert.True(ui["bag/49/use"].Focused);
    }

    [Fact]
    public void AKeyPressDoesNotScanTheDisabledTail()
    {
        int CountBinds(int count)
        {
            int calls = 0;
            var ui = Layout();
            ui.BindList("bag", Keys(count), row =>
            {
                calls++;
                row.Set("use", enabled: row.Index == 0);
            });
            ui.Arrange(new(64, 14));
            calls = 0;
            ui.Navigate("down");
            log.WriteLine($"{count} rows, {calls} binds for one down");
            return calls;
        }
        int small = CountBinds(100), large = CountBinds(10_000);
        Assert.Equal(small, large);
        Assert.Equal(1, small);
    }

    [Fact]
    public void FocusCanMoveToADisabledNeighbourAfterRemovalButNotThroughAModal()
    {
        var ui = Layout(after: """
            ,{"kind":"box","name":"dialog","blocks":true,"children":[{"kind":"button","name":"close"}]}
            """);
        ui.Set("dialog", visible: false);
        ui.BindList("bag", Keys(5), Bind);
        ui.Arrange(new(60, 58));
        ui.Navigate("down");
        ui.BindList("bag", new UiKeys(["0", "2", "3", "4"]), r => r.Set("use", enabled: r.Key != "2"));
        ui.Arrange(new(60, 58));
        Assert.True(ui["bag/2/use"].Focused);
        ui.Set("dialog");
        ui.Arrange(new(60, 58));
        ui.Navigate("up");
        Assert.True(ui["close"].Focused);
        ui.Set("dialog", visible: false);
        ui.Arrange(new(60, 58));
        Assert.True(ui["bag/2/use"].Focused);
    }

    [Fact]
    public void SetRejectsFullItemNamesEvenBeforeLayoutAndOutsideThePage()
    {
        var ui = Layout();
        ui.BindList("bag", Keys(5), Bind);
        void Reject(string name)
        {
            var ex = Assert.Throws<ArgumentException>(() => ui.Set(name, enabled: false));
            Assert.Contains("BindList", ex.Message);
        }
        Reject("bag/0/use");
        ui.Arrange(new(40, 14));
        Reject("bag/0/use");
        Reject("bag/4/use");
        ui.Arrange(new(40, 14));
        Assert.True(ui["bag/0/use"].CanPress);
    }

    [Fact]
    public void BlocksIsRejectedAtItsExactPathInsideTheTemplate()
    {
        var error = Assert.Throws<UiLayoutException>(() => Layout(item: """
            {"kind":"box","name":"row","blocks":true,"children":[
                {"kind":"stack","name":"panel","axis":"vertical","blocks":true}]}
            """));
        Assert.Contains(error.Errors, e => e.Path == "$.root.children[0].item.blocks" && e.Message.Contains("list"));
        Assert.Contains(error.Errors, e => e.Path == "$.root.children[0].item.children[0].blocks" && e.Message.Contains("list"));
    }

    [Fact]
    public void HorizontalWheelDoesNotMoveItsSibling()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"stack","name":"root","axis":"vertical","children":[
                {"kind":"list","name":"top","axis":"horizontal","itemSize":20,
                 "item":{"kind":"button","name":"use"}},
                {"kind":"list","name":"bottom","axis":"horizontal","itemSize":20,
                 "item":{"kind":"button","name":"use"}}]}}
            """);
        var keys = Keys(12);
        ui.BindList("top", keys, Bind);
        ui.BindList("bottom", keys, Bind);
        ui.Arrange(new(50, 50));
        ui.Wheel(new(10, 30), 1, 0);
        Assert.True(ui["top/0/use"].CanPress);
        Assert.Equal("scrolledOut", ui["bottom/0/use"].Reason);
        Assert.Same(ui["bottom/1/use"], ui.HitTest(new(5, 30)));
    }
}
