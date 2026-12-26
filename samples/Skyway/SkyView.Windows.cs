using Engine.Cli;
using Engine.Core;
using Engine.Direct3D11;
using Engine.Rendering;
using Engine.ThreeD;
using Engine.Windows;

namespace Skyway;

internal sealed class SkyView : IGameView<SkyGame, Drive>
{
    private const int Width = SkyFrame.Width, Height = SkyFrame.Height;
    public static readonly Size Size = SkyFrame.Size;
    public static readonly RectangleF Pause = SkyFrame.Pause;
    private readonly IRenderer3D _renderer;
    public object Info { get; }
    private readonly PixelSurface _surface = new(Width, Height);
    private readonly Font _title = new("Segoe UI", 26, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel);
    private readonly Font _label = new("Malgun Gothic", 16, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _digits = new("Consolas", 21, FontStyle.Bold, GraphicsUnit.Pixel);

    private SkyView(IRenderer3D renderer, object info)
    {
        _renderer = renderer;
        Info = info;
    }

    public static SkyView Open(string mode, string? shader)
    {
        if (mode == "cpu" && shader != null) throw new ArgumentException("Custom HLSL requires gpu or warp.");
        string? fallback = null;
        if (mode != "cpu")
        {
            var driver = mode == "warp" ? ShaderDriver.Warp : ShaderDriver.Hardware;
            string file = shader ?? Path.Combine(AppContext.BaseDirectory, "data", "Surface.hlsl");
            try
            {
                var gpu = new ShaderRenderer3D(Width, Height, driver, File.ReadAllText(file), Path.GetFileName(file));
                return new SkyView(gpu, new
                {
                    backend = driver == ShaderDriver.Warp ? "warp" : "gpu",
                    gpu.Adapter, shader = Path.GetFileName(file), api = "D3D11", profile = "5_0"
                });
            }
            catch (Exception ex) when (mode == "auto" && shader == null &&
                ex is GraphicsUnavailableException or DllNotFoundException)
            {
                fallback = ex.Message;
            }
        }
        return new SkyView(new Renderer3D(Width, Height), new { backend = "cpu", fallback });
    }

    public void Play(SkyGame game, Recording<Drive>? tape) => Program.Play(this, game, tape);

    public void Capture(SkyGame game, string path) => GameWindow.SavePng(Size, path, g => Draw(g, game));

    private readonly Frame2D _frame = new();

    public void Draw(Graphics g, SkyGame game, bool paused = false, PointF? pointer = null, bool muted = false)
    {
        SkyFrame.Draw(game, _frame, paused, pointer, muted);
        _frame.End();
        Paint(g, game, _frame);
    }

    public void Paint(Graphics g, SkyGame game, Frame2D frame)
    {
        FrameRenderer.Draw(g, frame, name =>
        {
            if (name != "scene3d") throw new InvalidOperationException($"Unknown sprite '{name}'.");
            new SkyScene(_renderer, legacyGate: true).Draw(game);
            return _surface.Upload(_renderer.Pixels);
        }, text => text.Font switch
        {
            SkyFrame.TitleFace => _title,
            "Malgun Gothic" => _label,
            "Consolas" => _digits,
            _ => null
        });
    }

    public void Dispose()
    {
        (_renderer as IDisposable)?.Dispose();
        _surface.Dispose();
        _title.Dispose();
        _label.Dispose();
        _digits.Dispose();
    }
}
