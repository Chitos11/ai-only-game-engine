using System.Numerics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Starter;
using Sunpost;

namespace Engine.Windows.Tests;

public sealed class BindingWindowTests
{
    private static string Data(string file) => Path.Combine(AppContext.BaseDirectory, "Starter", file);
    private static InputProfile<Input> Profile => new(Data("input.json"), ["right", "restart", "close"], [],
        state => new Input(state.Down("right")));

    [Fact]
    public void PortableKeyboardHasOneDistinctWinFormsKeyPerName()
    {
        var map = WindowsControls.Keyboard;
        Assert.Equal(ControlNames.Keyboard.Order(), map.Keys.Order());
        Assert.Equal(map.Count, map.Values.Distinct().Count());
        Assert.DoesNotContain(Keys.None, map.Values);
        Assert.Equal(Keys.D7, map["7"]);
        Assert.Equal(Keys.Menu, map["Alt"]);
        Assert.Equal(Keys.ControlKey, map["Control"]);
        Assert.Equal(Keys.ShiftKey, map["Shift"]);
        Assert.Equal(ControlNames.PadButtons.Order(), WindowsControls.PadButtons.Keys.Order());
        Assert.Equal(WindowsControls.PadButtons.Count, WindowsControls.PadButtons.Values.Distinct().Count());
    }

    [Fact]
    public void DisconnectedPadCannotContributeButtonsOrStickValues()
    {
        var controls = new WindowsControls(CourierControls.Create(
            Path.Combine(AppContext.BaseDirectory, "Sunpost", "input.json")).Load());
        HashSet<Keys> none = [];
        var pad = new PadState(PadButton.A, Vector2.One, Connected: true);
        controls.Update(none, none, pad);
        Assert.True(controls.State.Pressed("jump"));
        Assert.Equal(1, controls.State.Axis("move"));
        controls.Update(none, none, pad with { Connected = false });
        Assert.True(controls.State.Released("jump"));
        Assert.False(controls.State.Down("jump"));
        Assert.Equal(0, controls.State.Axis("move"));
    }

    [Fact]
    public void EmptyPadSlotWaitsTwoSecondsButConnectedPadIsReadEveryTick()
    {
        var controls = new WindowsControls(CourierControls.Create(
            Path.Combine(AppContext.BaseDirectory, "Sunpost", "input.json")).Load());
        var state = controls.State;
        HashSet<Keys> keys = [], taps = [];
        int reads = 0;
        var pad = new PadState(PadButton.A, Vector2.One, Connected: false);
        PadState Read() { reads++; return pad; }
        void Tick(long ms) => controls.Poll(keys, taps, ms, Read);

        Tick(0);
        Assert.Equal(1, reads);
        Assert.False(state.Down("jump"));
        Assert.Equal(0, state.Axis("move"));
        pad = pad with { Connected = true };
        keys.Add(Keys.A);
        for (int i = 1; i < 120; i++) Tick(i * 1000 / 60);
        Tick(1999);
        Assert.Equal(1, reads);
        Assert.Equal(-1, state.Direction("move"));
        keys.Clear();
        Tick(2000);
        Assert.Equal(2, reads);
        Assert.True(state.Pressed("jump"));
        Assert.Equal(1, state.Axis("move"));
        Tick(2000); // Two catch-up ticks can share a wall-clock timestamp.
        Assert.Equal(3, reads);
        Assert.False(state.Pressed("jump"));

        pad = pad with { Connected = false };
        Tick(2016);
        Assert.Equal(4, reads);
        Assert.True(state.Released("jump"));
        Assert.Equal(0, state.Axis("move"));
        pad = pad with { Connected = true };
        Tick(4015);
        Assert.Equal(4, reads);
        Assert.False(state.Down("jump"));
        Assert.False(state.Released("jump"));
        Tick(4016);
        Assert.Equal(5, reads);
        Assert.True(state.Pressed("jump"));
        Assert.Equal(1, state.Axis("move"));
    }

    [DllImport("user32.dll", EntryPoint = "PostMessageW", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool PostMessage(nint handle, uint message, nint key, nint flags);

    private static void OnUiThread(Action run)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { run(); }
            catch (Exception e) { failure = ExceptionDispatchInfo.Capture(e); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)));
        failure?.Throw();
    }

    // Keep the WinForms message pump and key preprocessing, but control elapsed time.
    private static void Show(GameWindow window)
    {
        window.Opacity = 0;
        window.ShowInTaskbar = false;
        var timer = (System.Windows.Forms.Timer)typeof(GameWindow).GetField("_timer",
            BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        window.Activated += (_, _) => timer.Stop();
        window.Show();
    }

    private static void Key(GameWindow window, Keys key, bool down)
    {
        bool system = key is Keys.Menu or Keys.F10;
        uint message = system ? 0x104u : 0x100u; // WM_SYSKEYDOWN or WM_KEYDOWN
        int flags = down ? 1 : unchecked((int)0xc0000001);
        if (key == Keys.Menu && down) flags |= 1 << 29;
        Assert.True(PostMessage(window.Handle, down ? message : message + 1, (int)key, flags));
        Application.DoEvents();
    }

    private static void Step(GameWindow window, int ms) => typeof(GameWindow)
        .GetMethod("Advance", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(window, [TimeSpan.FromMilliseconds(ms)]);

    [Theory]
    [InlineData(null)]
    [InlineData("F4")]
    [InlineData("Alt")]
    public void AltF4ClosesSunpostRegardlessOfJumpBinding(string? jumpKey) => OnUiThread(() =>
    {
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sunpost/input.json")))!;
        if (jumpKey != null) config["buttons"]!["jump"] = new JsonArray(jumpKey);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, config.ToJsonString());
            using var window = GameWindow.WithControls("close", new(960, 640), 60, CourierControls.Create(path),
                (_, _) => Assert.Fail("Alt+F4 must close before the next tick"), _ => { }, () => Assert.Fail());
            Show(window);
            Key(window, Keys.Menu, true);
            Assert.True(window.Pressed(Keys.Menu));
            // WM_SYSKEYDOWN with the Alt context bit set. Posted messages do not change GetKeyState.
            Assert.True(PostMessage(window.Handle, 0x104u, (int)Keys.F4, (1 << 29) | 1));
            Application.DoEvents();
            Assert.True(window.IsDisposed);
        }
        finally { File.Delete(path); }
    });

    [Theory]
    [InlineData("restart")]
    [InlineData("close")]
    public void MappedWindowChecksItsOwnShortcutsAtCreation(string missing) => OnUiThread(() =>
    {
        var config = JsonNode.Parse(File.ReadAllText(Data("input.json")))!;
        config["buttons"]!.AsObject().Remove(missing);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, config.ToJsonString());
            var profile = new InputProfile<Input>(path, ["right"], [], state => new Input(state.Down("right")));
            var error = Assert.Throws<InvalidDataException>(() =>
            {
                using var window = GameWindow.WithControls("missing", new(320, 240), 60, profile,
                    (_, _) => { }, _ => { }, () => { });
            });
            Assert.StartsWith($"$.buttons.{missing}:", error.Message);
        }
        finally { File.Delete(path); }
    });

    [Fact]
    public void WindowKeysAdvanceTheGameAndRestartClearsPendingInputAndClock() => OnUiThread(() =>
    {
        var game = new Demo(File.ReadAllText(Data("level.json")));
        int restarts = 0;
        using var window = GameWindow.WithControls("test", new(320, 240), game.TickRate, Profile,
            (_, input) => game.Step(input), _ => { }, () => { game = game.Restart(); restarts++; });
        Show(window);
        Key(window, Keys.D, true);
        Key(window, Keys.D, false);
        Step(window, 17);
        Assert.Equal(1, game.X);
        Key(window, Keys.R, true);
        Step(window, 30);
        Assert.Equal(1, restarts);
        Assert.Equal(0, game.Tick);
        Assert.False(window.Pressed(Keys.R));
        Step(window, 5);
        Assert.Equal(0, game.Tick);
        Step(window, 12);
        Assert.Equal(1, game.Tick);
        Assert.Equal(0, game.X);
        Assert.Equal(1, restarts);
        Key(window, Keys.R, false);
        Key(window, Keys.Escape, true);
        Step(window, 17);
        Assert.True(window.IsDisposed);
    });

    [Fact]
    public void EverySunpostJumpKeySurvivesMessagePreprocessingAndMatchesTheCli() => OnUiThread(() =>
    {
        var config = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sunpost/input.json")))!;
        var buttons = config["buttons"]!;
        // Isolate jump even on R and Escape. The host test exercises both shortcuts separately.
        buttons["restart"] = new JsonArray("Pad.Y");
        buttons["close"] = new JsonArray("Pad.Back");
        string path = Path.GetTempFileName();
        try
        {
            foreach (var (name, key) in WindowsControls.Keyboard)
            {
                buttons["jump"] = new JsonArray(name);
                File.WriteAllText(path, config.ToJsonString());
                var profile = CourierControls.Create(path);
                var cli = new GameCli<CourierGame, Sunpost.Control>
                {
                    DefaultScene = "unused", Load = _ => throw new Exception("input loaded the game"),
                    Inspect = (_, _) => new { }, Controls = profile
                };
                using var output = new StringWriter();
                Assert.Equal(0, cli.Run(["input", "--keys", name], output));
                var expected = JsonNode.Parse(output.ToString())!["input"];
                Sunpost.Control? received = null;
                using var window = GameWindow.WithControls("bindings", new(960, 640), 60, profile,
                    (_, input) => received = input, _ => { }, () => Assert.Fail(name));
                bool preview = false, down = false, up = false;
                window.PreviewKeyDown += (_, e) => preview |= e.KeyCode == key;
                window.KeyDown += (_, e) => down |= e.KeyCode == key;
                window.KeyUp += (_, e) => up |= e.KeyCode == key;
                Show(window);
                Key(window, key, true);
                Step(window, 17);
                Assert.True(preview && down && received is { Jump: true }, $"Key down: {name}");
                Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(GameJson.Write(received))), name);
                received = null;
                Key(window, key, false);
                Step(window, 17);
                Assert.True(up && received is { Jump: false }, $"Key up: {name}");
            }
        }
        finally { File.Delete(path); }
    });
}
