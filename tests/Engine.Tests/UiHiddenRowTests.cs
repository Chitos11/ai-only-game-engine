using System.Drawing;
using Engine.Cli;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class UiHiddenRowTests(ITestOutputHelper log)
{
    // Six 10px slots, optionally followed by an outside button in the direction of travel.
    private static UiLayout Shop(bool horizontal, bool tab, Action<UiRow> bind, int count = 30)
    {
        string outside = !tab ? "" : horizontal
            ? """,{"kind":"button","name":"tab","x":60,"y":20,"width":20,"height":20}"""
            : """,{"kind":"button","name":"tab","x":20,"y":60,"width":20,"height":20}""";
        var ui = UiLayout.Parse($$$"""
            {"format":1,"root":{"kind":"box","name":"root","children":[
              {"kind":"list","name":"bag","axis":"{{{(horizontal ? "horizontal" : "vertical")}}}",
               "width":60,"height":60,"itemSize":10,"item":{"kind":"box","name":"row","children":[
                 {"kind":"box","name":"panel","children":[{"kind":"button","name":"buy"}]}]}}
              {{{outside}}}]}}
            """);
        ui.BindList("bag", new UiKeys(Enumerable.Range(0, count).Select(i => $"k{i}")), bind);
        ui.Arrange(new Size(80, 80));
        return ui;
    }

    private static void At(UiLayout ui, int index) =>
        Assert.Equal($"bag/k{index}/buy", Assert.Single(ui.Elements, e => e.Focused).Name);

    [Theory]
    [InlineData(false, 10, true)]
    [InlineData(true, 10, true)]
    [InlineData(false, 20, false)]
    [InlineData(true, 20, false)]
    public void CrossHiddenRowsBeforeLeavingTheList(bool horizontal, int lastHidden, bool tab)
    {
        var ui = Shop(horizontal, tab, r => r.Set("buy", visible: r.Index < 10 || r.Index > lastHidden,
            enabled: r.Index != lastHidden + 1));
        string forward = horizontal ? "right" : "down";
        for (int i = 0; i <= 9; i++)
        {
            At(ui, i);
            ui.Navigate(forward);
        }
        At(ui, lastHidden + 1);
        ui.Confirm();
        Assert.Null(ui.TakePress());
        ui.Navigate(horizontal ? "left" : "up");
        At(ui, 9);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NoFocusCanCrossSeveralHiddenPages(bool horizontal)
    {
        var ui = Shop(horizontal, false, r => r.Set("panel", visible: r.Index > 20));
        Assert.DoesNotContain(ui.Elements, e => e.Focused);
        ui.Navigate(horizontal ? "right" : "down");
        At(ui, 21);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EnterFromOutsideAcrossAHiddenLastPage(bool horizontal)
    {
        var ui = Shop(horizontal, true, r => r.Set("buy", visible: r.Index < 15));
        ui.Scroll("bag", int.MaxValue);
        Assert.True(ui["tab"].Focused);
        ui.Navigate(horizontal ? "left" : "up");
        At(ui, 14);
        long saved = ui["bag"].List!.Offset;
        ui.Navigate(horizontal ? "right" : "down");
        Assert.True(ui["tab"].Focused);
        Assert.Equal(saved, ui["bag"].List!.Offset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HidingAPurchasedButtonDoesNotTrapThePreviousRow(bool horizontal)
    {
        bool purchased = false;
        var ui = Shop(horizontal, true, r => r.Set("buy", visible: !purchased || r.Index != 5));
        string forward = horizontal ? "right" : "down";
        for (int i = 0; i < 5; ++i) ui.Navigate(forward);
        ui.Confirm();
        Assert.Equal("bag/k5/buy", ui.TakePress()?.Name);
        purchased = true;
        ui.Arrange(new(80, 80));
        At(ui, 4);
        ui.Navigate(forward);
        At(ui, 6);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MixedListsVisitExactlyTheShownButtonsInBothDirections(bool horizontal)
    {
        var random = new Random(horizontal ? 8652 : 8653);
        string forward = horizontal ? "right" : "down";
        string back = horizontal ? "left" : "up";
        for (int trial = 0; trial < 500; trial++)
        {
            int[] flags = Enumerable.Range(0, 30).Select(_ => random.Next(5)).ToArray();
            var ui = Shop(horizontal, false, r =>
            {
                int flag = flags[r.Index];
                r.Set("row", visible: flag != 0);
                r.Set("panel", visible: flag != 1);
                r.Set("buy", visible: flag != 2, enabled: flag != 3);
            });
            var expected = Enumerable.Range(0, flags.Length).Where(i => flags[i] >= 3).ToArray();
            if (!ui.Elements.Any(e => e.Focused)) ui.Navigate(forward);
            if (expected.Length == 0)
            {
                Assert.DoesNotContain(ui.Elements, e => e.Focused);
                continue;
            }
            foreach (int i in expected)
            {
                At(ui, i);
                Assert.Equal(flags[i] == 4, ui[$"bag/k{i}/buy"].CanPress);
                ui.Navigate(forward);
            }
            foreach (int i in expected.Reverse())
            {
                At(ui, i);
                ui.Navigate(back);
            }
            At(ui, expected[0]);
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(10000)]
    public void SearchBindsSkippedRowsOnlyOnceAndStopsAtADisabledButton(int count)
    {
        var calls = new int[count];
        var ui = Shop(false, true, r =>
        {
            calls[r.Index]++;
            r.Set("panel", visible: r.Index < 6 || r.Index >= 46, enabled: r.Index != 46);
        }, count);
        for (int i = 0; i < 5; ++i) ui.Navigate("down");
        Array.Clear(calls);
        ui.Navigate("down");
        log.WriteLine($"{count} rows, {calls.Sum()} bindings to skip 40 hidden rows");
        At(ui, 46);
        Assert.Equal(41, calls.Sum());
        Assert.All(calls[6..47], n => Assert.Equal(1, n));
    }

    [Fact]
    public void OutsideEntryHonorsDistanceAndBlockingPanelsOnHiddenPages()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"root","children":[
              {"kind":"list","name":"far","axis":"vertical","height":20,"itemSize":10,
               "item":{"kind":"button","name":"use"}},
              {"kind":"list","name":"near","axis":"vertical","height":20,"y":20,"itemSize":10,
               "item":{"kind":"button","name":"use"}},
              {"kind":"button","name":"tab","y":40,"height":10},
              {"kind":"box","name":"dialog","blocks":true,"children":[
                {"kind":"button","name":"close","y":40,"height":10}]}]}}
            """);
        int calls = 0;
        var keys = new UiKeys(["first", "second", "third"]);
        void Bind(UiRow row)
        {
            calls++;
            row.Set("use", visible: row.Index == 0);
        }
        ui.BindList("far", keys, Bind);
        ui.BindList("near", keys, Bind);
        ui.Arrange(new(60, 50));
        ui.Scroll("far", 10);
        ui.Scroll("near", 10);
        calls = 0;
        ui.Navigate("up");
        Assert.True(ui["close"].Focused);
        Assert.Equal(0, calls);
        ui.Set("dialog", visible: false);
        ui.Arrange(new(60, 50));
        Assert.True(ui["tab"].Focused);
        ui.Navigate("up");
        Assert.True(ui["near/first/use"].Focused);
        Assert.Equal(10, ui["far"].List!.Offset);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EnterPastAnEmptyFirstPage(bool horizontal, bool fromSide)
    {
        int[] calls = new int[30];
        var ui = Shop(horizontal, true, r =>
        {
            calls[r.Index]++;
            r.Set("panel", visible: r.Index >= 10);
        });
        if (fromSide)
        {
            ui["tab"].X = horizontal ? 20 : 60;
            ui["tab"].Y = horizontal ? 60 : 20;
            ui.Arrange(new(80, 80));
        }
        Assert.True(ui["tab"].Focused);
        Array.Clear(calls);
        ui.Navigate(horizontal != fromSide ? "left" : "up");
        At(ui, 10);
        Assert.All(calls, n => Assert.InRange(n, 0, 1));
        for (int i = 10; i < 30; ++i)
        {
            At(ui, i);
            ui.Navigate(horizontal ? "right" : "down");
        }
        if (!fromSide) Assert.True(ui["tab"].Focused);
    }

    [Fact]
    public void EmptyListDoesNotStealOutsideFocus()
    {
        var ui = UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"root","children":[
              {"kind":"list","name":"far","axis":"vertical","height":20,"itemSize":10,
               "item":{"kind":"button","name":"use"}},
              {"kind":"list","name":"near","axis":"vertical","height":20,"y":20,"itemSize":10,
               "item":{"kind":"button","name":"use"}},
              {"kind":"button","name":"tab","y":40,"height":10},
              {"kind":"box","name":"dialog","blocks":true,"children":[
                {"kind":"button","name":"close","y":40,"height":10}]}]}}
            """);
        var keys = new UiKeys(["first", "second", "third", "last"]);
        int[] calls = new int[keys.Count];
        ui.BindList("far", keys, r => r.Set("use", visible: r.Index == 3));
        ui.BindList("near", keys, r => { calls[r.Index]++; r.Set("use", visible: false); });
        ui.Arrange(new(60, 50));
        Array.Clear(calls);
        ui.Navigate("up");
        Assert.True(ui["close"].Focused);
        Assert.Equal(0, calls.Sum());
        ui.Set("dialog", visible: false);
        ui.Arrange(new(60, 50));
        Array.Clear(calls);
        ui.Navigate("up");
        Assert.True(ui["far/last/use"].Focused);
        Assert.Equal(0, ui["near"].List!.Offset);
        Assert.All(calls, n => Assert.InRange(n, 0, 1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OutsideCanReachAllShownRows(bool horizontal)
    {
        var random = new Random(horizontal ? 612 : 613);
        for (int trial = 0; trial < 500; trial++)
        {
            var shown = Enumerable.Range(0, 30).Where(i => i >= 6 && random.Next(3) != 0).ToArray();
            var ui = Shop(horizontal, true, r => r.Set("buy", visible: shown.Contains(r.Index)));
            Assert.True(ui["tab"].Focused);
            ui.Navigate(horizontal ? "left" : "up");
            foreach (int index in shown)
            {
                At(ui, index);
                ui.Navigate(horizontal ? "right" : "down");
            }
            Assert.True(ui["tab"].Focused);
        }
    }

    [Fact]
    public void FailedSearchKeepsThePageAndFocus()
    {
        var ui = Shop(false, false, r => r.Set("row", visible: r.Index < 7));
        for (int i = 0; i < 6; i++) ui.Navigate("down");
        At(ui, 6);
        long saved = ui["bag"].List!.Offset;
        ui.Navigate("down");
        At(ui, 6);
        Assert.Equal(saved, ui["bag"].List!.Offset);
    }
}
