using System.Text.Json;
using Engine.Core;
using Engine.Cli;

namespace Engine.Tests;

public sealed class ViewTests
{
    private sealed class Demo() : Simulation<int>(60)
    {
        protected override void Update(int input) { }
    }

    private sealed class View(string backend, string? shader) : IGameView<Demo, int>
    {
        public object Info => new { backend, shader };
        public long? CapturedTick { get; private set; }
        public bool Disposed { get; private set; }
        public void Capture(Demo game, string path) => CapturedTick = game.Tick;
        public void Play(Demo game, Recording<int>? record) => record?.Append(1);
        public void Dispose() => Disposed = true;
    }

    private sealed class Window(Demo game, bool sync) : IPlayWindow<Demo, int>
    {
        public Demo Game => game;
        public string Driver => "sdl-test";
        public string Device => "test";
        public bool Vsync => sync;
        public void Play(Recording<int>? tape) => game.Step(1);
        public void Dispose() { }
    }

    private static GameCli<Demo, int> Game(bool sky = false, bool window = true, bool render = true,
        bool unavailable = false) => new()
    {
        DefaultScene = "test",
        Load = _ => new(),
        Inspect = (game, _) => new { game.Tick },
        Window = !window ? null : new("sdl", (game, sync, _) =>
            unavailable ? throw new InvalidDataException("No display") : new Window(game, sync)),
        Play = sky ? null : (_, _) => { },
        Capture = sky ? null : (_, file) => File.WriteAllText(file, "legacy"),
        Renderers = sky ? ["auto", "warp", "cpu", "gpu"] : [],
        OpenView = sky ? (mode, shader) => new View(mode, shader) : null,
        DrawFrame = (_, f) => f.Begin(16, 16),
        Render = !render ? null : new(typeof(string), (_, _, _, stream) =>
        {
            stream.WriteByte(42);
            return new("sdl-test", "test") { TruncatedLines = 2, Warnings = ["font test"] };
        })
    };

    private static JsonElement Invoke(GameCli<Demo, int> game, int code, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int actual = game.RunApp(args, output, error);
        Assert.True(code == actual, $"{actual}: {output}{error}");
        using var doc = JsonDocument.Parse((code == 0 ? output : error).ToString());
        return doc.RootElement.Clone();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DefaultPlayAndStartupPreferTheWindow(bool sky)
    {
        var cli = Game(sky);
        foreach (string[] args in new string[][] { [], ["play"], ["play", "--renderer", "sdl"] })
        {
            var result = Invoke(cli, 0, args);
            Assert.Equal("sdl-test", result.GetProperty("driver").GetString());
            Assert.Equal(1, result.GetProperty("tick").GetInt32());
        }
        string mode = sky ? "auto" : "winforms";
        Assert.False(Invoke(cli, 0, "play", "--renderer", mode).TryGetProperty("driver", out _));
        Assert.Contains(mode, Invoke(cli, 2, "play", "--renderer", "bad").GetProperty("error").GetString());
        Assert.Contains("--renderer sdl", Invoke(cli, 2, "play", "--renderer", mode, "--vsync", "false")
            .GetProperty("error").GetString());
        var failure = Invoke(Game(sky, unavailable: true), 2, "play").GetProperty("error").GetString();
        Assert.Contains("No display", failure);
        Assert.Contains("--renderer " + mode, failure);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CaptureUsesRenderAndPreservesExplicitViews(bool sky)
    {
        var temp = Directory.CreateTempSubdirectory();
        try
        {
            string PathFor(string id) => Path.Combine(temp.FullName, id + ".png");
            var cli = Game(sky);
            var frame = Invoke(cli, 0, "render", "--ticks", "3", "--out", PathFor("frame"));
            var capture = Invoke(cli, 0, "capture", "--ticks", "3", "--out", PathFor("capture"));
            foreach (string key in new[] { "tick", "driver", "device", "truncatedLines", "missingFonts", "warnings" })
                Assert.Equal(frame.GetProperty(key).GetRawText(), capture.GetProperty(key).GetRawText());
            Assert.False(capture.TryGetProperty("renderer", out _));
            Assert.Equal(File.ReadAllBytes(PathFor("frame")), File.ReadAllBytes(PathFor("capture")));
            string mode = sky ? "warp" : "winforms";
            var old = Invoke(cli, 0, "capture", "--renderer", mode, "--out", PathFor("legacy"));
            if (sky) Assert.Equal(mode, old.GetProperty("renderer").GetProperty("backend").GetString());
            else Assert.Equal("legacy", File.ReadAllText(PathFor("legacy")));
            Assert.Contains(mode, Invoke(cli, 2, "capture", "--renderer", "bad", "--out", PathFor("bad"))
                .GetProperty("error").GetString());
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void WindowOnlyStartupAndLibraryHelpAreIndependent()
    {
        var game = new GameCli<Demo, int>
        {
            DefaultScene = "test", Load = _ => new(), Inspect = (g, _) => new { g.Tick },
            Window = new("sdl", (g, sync, _) => new Window(g, sync))
        };
        Assert.Equal("sdl-test", Invoke(game, 0).GetProperty("driver").GetString());
        using var result = new StringWriter();
        Assert.Equal(0, game.Run([], result));
        Assert.Contains("commands", result.ToString());
    }

    [Fact]
    public void ShaderWithoutRendererKeepsAutomaticDesktopSelection()
    {
        foreach (var command in new[] { "play", "capture" })
        {
            string[] args = command == "play" ? [command] : [command, "--out", "ignored.png"];
            var view = Invoke(Game(true), 0, [.. args, "--shader", "custom.hlsl"]).GetProperty("renderer");
            Assert.Equal("auto", view.GetProperty("backend").GetString());
            Assert.Equal("custom.hlsl", view.GetProperty("shader").GetString());
            Assert.Contains("warp", Invoke(Game(true), 2, [.. args, "--renderer", "sdl", "--shader", "custom.hlsl"])
                .GetProperty("error").GetString());
        }
    }

    [Fact]
    public void MissingWindowOrRendererRetainsDesktopDelegates()
    {
        Assert.False(Invoke(Game(window: false), 0, "play").TryGetProperty("driver", out _));
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.png");
        try
        {
            Invoke(Game(render: false), 0, "capture", "--out", file);
            Assert.Equal("legacy", File.ReadAllText(file));
            Assert.Equal("auto", Invoke(Game(true, render: false), 0, "capture", "--out", "ignored.png")
                .GetProperty("renderer").GetProperty("backend").GetString());
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void RendererOnlyOpensForPresentationAndClosesAfterUse()
    {
        View? opened = null;
        var cli = new GameCli<Demo, int>
        {
            DefaultScene = "test", Load = _ => new Demo(), Inspect = (game, _) => new { game.Tick },
            Renderers = ["auto", "warp"],
            OpenView = (mode, shader) => opened = new View(mode, shader)
        };
        using var output = new StringWriter();
        Assert.Equal(0, cli.Run(["run", "--ticks", "30"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, cli.Run(["run", "--shader", "x.hlsl"], TextWriter.Null, TextWriter.Null));
        Assert.Equal(2, cli.Run(["play", "--renderer", "bad"], TextWriter.Null, TextWriter.Null));
        Assert.Null(opened);
        Assert.Equal(0, cli.Run(["capture", "--renderer", "warp", "--shader", "x.hlsl",
            "--ticks", "11", "--out", "ignored.png"], output, TextWriter.Null));
        Assert.NotNull(opened);
        Assert.True(opened.Disposed);
        Assert.Equal(11, opened.CapturedTick);
        using var document = JsonDocument.Parse(output.ToString());
        var info = document.RootElement.GetProperty("renderer");
        Assert.Equal("warp", info.GetProperty("backend").GetString());
        Assert.Equal("x.hlsl", info.GetProperty("shader").GetString());
        string file = Path.Combine(Path.GetTempPath(), $"view-{Guid.NewGuid():N}.json");
        try
        {
            using var saved = new StringWriter();
            Assert.Equal(0, cli.Run(["play", "--renderer", "warp", "--record", file], saved, TextWriter.Null));
            using var result = JsonDocument.Parse(saved.ToString());
            Assert.Equal("warp", result.RootElement.GetProperty("renderer").GetProperty("backend").GetString());
            Assert.Equal(1, result.RootElement.GetProperty("ticks").GetInt64());
            Assert.True(opened.Disposed);
        }
        finally { File.Delete(file); }
    }
}
