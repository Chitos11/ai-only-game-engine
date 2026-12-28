using System.Drawing;
using System.Text.Json;
using Engine.Cli;
using Engine.Controls;
using Engine.Rendering;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class TextInputTests(ITestOutputHelper log) : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string FileName => Path.Combine(root.FullName, "ui.json");
    private static string Level => Path.Combine(AppContext.BaseDirectory, "starter/level.json");
    private static Demo Game() => new(File.ReadAllText(Level));
    public void Dispose() => root.Delete(true);

    private const string Form = """
        {"format":1,"root":{"kind":"box","name":"root","children":[
          {"kind":"input","name":"name","maxLength":8,"width":100,"height":32,"next":{"right":"count"}},
          {"kind":"input","name":"count","accept":"integer","maxLength":4,"x":110,"width":80,"height":32},
          {"kind":"button","name":"save","submit":"name","y":42,"height":30,"width":80},
          {"kind":"box","name":"modal","blocks":true,"children":[{"kind":"button","name":"ok"}]}
        ]}}
        """;

    [Fact]
    public void InputsReceiveFocusAndNavigateLikeButtons()
    {
        var layout = UiLayout.Parse(Form);
        layout.Set("modal", visible: false);
        layout.Arrange(new(200, 80));
        Assert.True(layout["name"].Focused);
        Assert.Equal("name", layout.HitTest(new PointF(20, 10))?.Name);
        layout.Navigate("right");
        Assert.True(layout["count"].Focused);
    }

    [Fact]
    public void InvalidTemplateAndSubmitTargetExplainTheProblem()
    {
        var errors = Assert.Throws<UiLayoutException>(() => UiLayout.Parse("""
            {"format":1,"root":{"kind":"box","name":"root","children":[
              {"kind":"list","name":"rows","axis":"vertical","itemSize":20,
               "item":{"kind":"input","name":"entry"}},
              {"kind":"button","name":"send","submit":"root"}
            ]}}
            """)).Errors;
        foreach (var error in errors) log.WriteLine(error.Message);
        Assert.Contains(errors, e => e.Name == "entry" && e.Message.Contains("list", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Name == "send" && e.Message.Contains("input", StringComparison.Ordinal));
    }

    [Fact]
    public void BoundariesAreGraphemesAndAllChangesKeepNormalizedSingleLines()
    {
        var field = new TextField(4, false, false);
        field.Begin();
        field.Insert("👨‍👩‍👧‍👦🇰🇷e\u0301한A");
        Assert.Equal("👨‍👩‍👧‍👦🇰🇷é한", field.Draft);
        Assert.Equal(4, field.Cursor);
        field.Move(-1, false);
        field.Move(-1, true);
        Assert.Equal("é", field.Selected);
        field.Delete(false);
        Assert.Equal("👨‍👩‍👧‍👦🇰🇷한", field.Draft);
        field.Delete(true);
        Assert.Equal("👨‍👩‍👧‍👦한", field.Draft);
        field.Delete(true);
        Assert.Equal("한", field.Draft);
        field.Delete(false);
        field.Delete(true);
        Assert.Equal("", field.Draft);
        Assert.Equal(0, field.Cursor);
        field.Insert("ᄒ");
        field.Insert("ᅡ");
        field.Insert("ᆫ");
        Assert.Equal(("한", 1), (field.Draft, field.Cursor));
        field.Insert("\r\n\t\0\u001b\u0080\udc00글\ud800");
        Assert.Equal("한  글", field.Draft);
        field.Move(-1, false);
        field.Move(-1, true);
        field.Insert("👩‍🚀b");
        Assert.Equal("한 👩‍🚀글", field.Draft);
        Assert.Equal(3, field.Cursor);
        var number = new TextField(4, true, false);
        number.Begin();
        number.Insert("-2");
        Assert.Equal("", number.Draft);
        number.Insert("000123");
        Assert.Equal("0001", number.Draft);
    }

    [Fact]
    public void TenThousandEditsMatchAListOfWholeCharacters()
    {
        string[] alphabet = ["👨‍👩‍👧‍👦", "🇰🇷", "é", "한", "A", "글", " ", "0", "か", "q\u030a"];
        var random = new Random(4611);
        var expected = new List<string>();
        var edit = new TextField(20, false, false);
        edit.Begin();
        int cursor = 0, anchor = 0;
        for (int i = 0; i < 10_000; i++)
        {
            int op = random.Next(10);
            bool extend = random.Next(2) != 0;
            int start = Math.Min(cursor, anchor), end = Math.Max(cursor, anchor);
            if (op < 4)
            {
                string letter = alphabet[random.Next(alphabet.Length)];
                edit.Insert(letter);
                expected.RemoveRange(start, end - start);
                if (expected.Count < 20)
                {
                    expected.Insert(start, letter);
                    cursor = anchor = start + 1;
                }
            }
            else if (op < 6)
            {
                edit.Delete(op == 4);
                if (start == end)
                {
                    if (op == 4) start = Math.Max(0, start - 1);
                    else end = Math.Min(expected.Count, end + 1);
                }
                expected.RemoveRange(start, end - start);
                cursor = anchor = start;
            }
            else
            {
                if (op < 8)
                {
                    int step = op == 6 ? -1 : 1;
                    edit.Move(step, extend);
                    cursor = !extend && start != end ? step < 0 ? start : end :
                        Math.Clamp(cursor + step, 0, expected.Count);
                }
                else
                {
                    cursor = op == 8 ? 0 : expected.Count;
                    edit.Select(cursor, extend);
                }
                if (!extend) anchor = cursor;
            }
            Assert.Equal(string.Concat(expected), edit.Draft);
            Assert.Equal((cursor, anchor), (edit.Cursor, edit.Anchor));
        }
    }

    private UiProfile<Demo, Input> Profile(Action<Demo, UiLayout>? bind = null)
    {
        File.WriteAllText(FileName, Form);
        return new(FileName, new(200, 80), bind ?? ((_, ui) => ui.Set("modal", visible: false)),
            (_, _) => throw new Exception("Submit routed to Press"))
        { Submit = (name, value, input) => new Input(name == "name" && value == "한글") };
    }

    [Fact]
    public void DraftSurvivesRebindingAndLosingFocusButNotCancelHideOrRestart()
    {
        var game = Game();
        string hash = game.StateHash(), bound = "old";
        bool hide = false, enabled = true, modal = false;
        using var session = new UiSession<Demo, Input>(Profile((_, ui) =>
        {
            ui.Set("name", bound, visible: !hide, enabled: enabled);
            ui.Set("modal", visible: modal);
        }));
        var layout = session.Layout;
        var name = layout["name"];
        var field = name.Input!;
        void Check(string? draft, bool editing)
        {
            Assert.Equal(hash, session.Inspect(game));
            Assert.Equal(draft, field.Draft);
            Assert.Equal(editing, layout.Editing == name);
            Assert.Equal(draft ?? bound, name.Text);
        }
        Check(null, false);
        layout.Confirm();
        Check("old", true);
        field.Insert("!");
        bound = "new";
        Check("old!", true);
        layout.PointerDown(new PointF(190, 70));
        Check("old!", false);
        layout.Confirm();
        enabled = false;
        Check("old!", false);
        enabled = true;
        Check("old!", false);
        layout.Confirm();
        modal = true;
        Check("old!", false);
        modal = false;
        Check("old!", false);
        layout.Confirm();
        layout.EndEdit(discard: true);
        Check(null, false);
        layout.Confirm();
        field.Insert("?");
        hide = true;
        Check(null, false);
        hide = false;
        Check(null, false);
        Assert.True(layout["count"].Focused);
        layout.PointerDown(new PointF(99, 10));
        layout.PointerUp(new PointF(99, 10));
        field.Insert("!");
        Check("new!", true);
        layout.ResetInputs();
        Check(null, false);
        layout.Confirm();
        layout.Navigate("right");
        Check("new", false);
        Assert.True(layout["count"].Focused);
    }

    [Theory]
    [InlineData("disabled", "한글")]
    [InlineData("modal", "한글")]
    [InlineData("escape", null)]
    [InlineData("hidden", null)]
    [InlineData("restart", null)]
    public void EndingCompositionKeepsOrDiscardsTheWholeDraft(string action, string? expected)
    {
        var layout = UiLayout.Parse(Form);
        layout.Set("modal", visible: false);
        layout.Arrange(new(200, 80));
        layout.Confirm();
        var field = layout["name"].Input!;
        field.Insert("한");
        field.Compose("글");
        switch (action)
        {
            case "disabled": layout.Set("name", enabled: false); break;
            case "modal": layout.Set("modal", visible: true); break;
            case "escape": layout.EndEdit(discard: true); break;
            case "hidden": layout.Set("root", visible: false); break;
            case "restart": layout.ResetInputs(); break;
        }
        layout.Arrange(new(200, 80));
        Assert.Null(layout.Editing);
        Assert.False(field.Composing);
        Assert.Equal(expected, field.Draft);
    }

    [Theory]
    [InlineData("23", "0124")]
    [InlineData("-1", "014")]
    public void CompositionRespectsIntegerAndLengthAtTheOriginalCaret(string preedit, string expected)
    {
        var layout = UiLayout.Parse(Form);
        layout.Set("modal", visible: false);
        layout.Arrange(new(200, 80));
        layout.Navigate("right");
        layout.Confirm();
        var field = layout["count"].Input!;
        field.Insert("014");
        field.Move(-1, false);
        field.Compose(preedit);
        layout.Navigate("left");
        Assert.Equal(expected, field.Draft);
        Assert.False(field.Composing);
    }

    [Theory]
    [InlineData("validate", "12345", "tooLong", "maxLength=4")]
    [InlineData("ui", "1a", "notInteger", "accept=integer")]
    [InlineData("frame", "12345", "tooLong", "maxLength=4")]
    public void InvalidValuesAreReportedBeforeClicking(string command, string value, string reason, string rule)
    {
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = Level, Load = _ => Game(), Inspect = (g, id) => g.Snapshot(id),
            Ui = Profile((_, ui) =>
            {
                ui.Set("modal", visible: false);
                ui.Set("count", value);
            })
        };
        using var writer = new StringWriter();
        // FrameQuery wraps exceptions during drawing as game failures.
        Assert.Equal(command == "frame" ? 3 : 2, cli.Run([command], writer, writer));
        var error = JsonSerializer.Deserialize<JsonElement>(writer.ToString()).GetProperty("error").GetString()!;
        Assert.Contains("count", error);
        Assert.Contains(reason, error);
        Assert.Contains(rule, error);
        Assert.DoesNotContain(value, error);
    }

    [Fact]
    public void ValidateVisibleBindingsEvenWhenDisabledOrEditingButSkipHiddenSubtrees()
    {
        var game = Game();
        string value = "abc";
        bool show = false, parent = true, enabled = false;
        using var session = new UiSession<Demo, Input>(Profile((_, ui) =>
        {
            ui.Set("root", visible: parent);
            ui.Set("modal", visible: false);
            ui.Set("count", value, visible: show, enabled: enabled);
        }));
        session.Refresh(game);
        show = true;
        parent = false;
        session.Refresh(game);
        parent = true;
        Assert.Throws<InvalidDataException>(() => session.Refresh(game));
        value = "007";
        enabled = true;
        session.Refresh(game);
        session.Layout.BeginEdit(session.Layout["count"]);
        value = "12345";
        Assert.Throws<InvalidDataException>(() => session.Refresh(game));
        Assert.Equal("007", session.Layout["count"].Input!.Draft);
    }

    [Fact]
    public void ClickDragAndSubmissionsUseSnapshotsInTickOrder()
    {
        var game = Game();
        var saved = new List<(string, string)>();
        var profile = Profile() with { Submit = (name, text, input) => { saved.Add((name, text)); return input; } };
        using var session = new UiSession<Demo, Input>(profile);
        session.Refresh(game);
        var layout = session.Layout;
        var field = layout["name"].Input!;
        layout.Confirm();
        field.Insert("ABCD");
        layout.PointerDown(new PointF(1, 10));
        layout.PointerMove(new PointF(99, 10));
        layout.PointerUp(new PointF(99, 10));
        Assert.Equal("ABCD", field.Selected);
        field.Insert("한글");
        layout.PointerDown(new PointF(34, 50));
        layout.PointerUp(new PointF(34, 50));
        Assert.Null(layout.Editing);
        Assert.Null(field.Draft);
        layout.PointerDown(new PointF(120, 10));
        layout.PointerUp(new PointF(120, 10));
        layout["count"].Input!.Insert("0042");
        layout.Confirm();
        Assert.Empty(saved);
        var state = Pad();
        session.Tick(game, state, default, null);
        Assert.Equal(("name", "한글"), Assert.Single(saved));
        session.Tick(game, state, default, null);
        Assert.Equal(("count", "0042"), saved[1]);
    }

    private ControlState Pad()
    {
        string controls = Path.Combine(root.FullName, "buttons.json");
        File.WriteAllText(controls, """
            {"format":1,"buttons":{"up":["Up"],"down":["Down"],"left":["Left"],"right":["Pad.Right"],"confirm":["Pad.A"]},"axes":{}}
            """);
        return new ControlState(InputBindings.Read(controls));
    }

    [Fact]
    public void GamepadSubmitsChatThenLeavesTheNextDraftWhenNavigating()
    {
        var game = Game();
        string hash = game.StateHash();
        var profile = Profile();
        File.WriteAllText(FileName, Form.Replace("\"maxLength\":8", "\"keepEditing\":true", StringComparison.Ordinal));
        using var session = new UiSession<Demo, Input>(profile);
        var state = Pad();
        var layout = session.Layout;
        var field = layout["name"].Input!;
        Input Press(string key)
        {
            state.Update(new HashSet<string> { key });
            var input = session.Tick(game, state, default, null);
            state.Update(new HashSet<string>());
            return input;
        }
        Assert.Equal(default, Press("Pad.A"));
        Assert.Equal(64, field.MaxLength);
        field.Insert("한글");
        Assert.Equal(new Input(true), Press("Pad.A"));
        Assert.Equal("", field.Draft);
        Assert.Equal(layout["name"], layout.Editing);
        field.Insert("next");
        Assert.Equal(default, Press("Pad.Right"));
        Assert.Null(layout.Editing);
        Assert.True(layout["count"].Focused);
        Assert.Equal("next", field.Draft);
        Assert.Equal(hash, session.Inspect(game));
    }

    [Theory]
    [InlineData("한글")]
    [InlineData("한글")]
    public void QuietFieldsAndUnchangedSelectionDoNotAllocate(string binding)
    {
        var game = Game();
        using var session = new UiSession<Demo, Input>(Profile((_, ui) =>
        {
            ui.Set("name", binding);
            ui.Set("modal", visible: false);
        }));
        var state = Pad();
        var frame = new Frame2D();
        void Draw()
        {
            session.Tick(game, state, default, null);
            frame.Begin(200, 80);
            session.Draw(game, frame);
            frame.End();
        }
        for (int phase = 0; phase < 2; phase++)
        {
            if (phase == 1)
            {
                session.Layout.Confirm();
                session.Layout["name"].Input!.Move(-1, true);
            }
            AllocationCheck.Zero(() =>
            {
                for (int i = 0; i < 100; i++) Draw();
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 5000; i++) Draw();
                return GC.GetAllocatedBytesForCurrentThread() - start;
            }, log.WriteLine);
            Assert.Equal("한글", session.Layout["name"].Text);
        }
    }

    [Fact]
    public void NamedPreviewAndSubmitCheckStateAndNeverTruncateSilently()
    {
        string mode = "";
        var profile = Profile((_, ui) =>
        {
            ui.Set("modal", visible: mode == "blocked");
            ui.Set("name", visible: mode != "hidden", enabled: mode != "disabled");
            ui.Set("count", "07");
        });
        JsonElement Run(int code, params string[] options)
        {
            var cli = new GameCli<Demo, Input>
            {
                DefaultScene = Level, Load = _ => Game(), Inspect = (g, id) => g.Snapshot(id), Ui = profile
            };
            using var w = new StringWriter();
            int exit = cli.Run(["ui", ..options], w, w);
            Assert.True(exit == code, w + $" expected {code}, got {exit}");
            return JsonSerializer.Deserialize<JsonElement>(w.ToString());
        }
        var initial = Run(0).GetProperty("hash").GetString();
        var result = Run(0, "--draft", "name", "--text", "한글", "--name", "name");
        Assert.Equal(initial, result.GetProperty("hash").GetString());
        var row = result.GetProperty("elements")[0];
        Assert.Equal("한글", row.GetProperty("draft").GetString());
        Assert.Equal(2, row.GetProperty("cursor").GetInt32());
        Assert.Equal(8, row.GetProperty("maxLength").GetInt32());
        Assert.Equal("text", row.GetProperty("accept").GetString());
        foreach (var reason in new[] { "hidden", "blocked", "disabled" })
        {
            mode = reason;
            var reject = Run(1, "--submit", "name", "--text", "X");
            Assert.Equal(reason, reject.GetProperty("reason").GetString());
            Assert.Equal(initial, reject.GetProperty("hash").GetString());
            Assert.Equal(reason, Run(1, "--press", "save").GetProperty("reason").GetString());
        }
        mode = "";
        Assert.Equal("tooLong", Run(1, "--submit", "count", "--text", "12345").GetProperty("reason").GetString());
        Assert.Equal("notInteger", Run(1, "--submit", "count", "--text", "-1").GetProperty("reason").GetString());
        Assert.Equal("notInput", Run(1, "--submit", "save", "--text", "").GetProperty("reason").GetString());
        Run(0, "--submit", "count", "--text", "");
        Run(0, "--submit", "count", "--text", "0001");
        Run(0, "--submit", "name", "--text", "--hi");
        var sent = Run(0, "--submit", "name", "--text", "한글", "--record", Path.Combine(root.FullName, "name.json"));
        Assert.Equal(initial, sent.GetProperty("beforeHash").GetString());
        Assert.NotEqual(initial, sent.GetProperty("hash").GetString());
        Assert.True(sent.GetProperty("input").GetProperty("right").GetBoolean());
        Assert.Equal(sent.GetProperty("hash").GetString(),
            Run(0, "--press", "save", "--draft", "name", "--text", "한글").GetProperty("hash").GetString());
        profile = profile with { Submit = null };
        Assert.Contains("Submit", Run(2).GetProperty("error").GetString());
    }
}
