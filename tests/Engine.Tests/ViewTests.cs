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
