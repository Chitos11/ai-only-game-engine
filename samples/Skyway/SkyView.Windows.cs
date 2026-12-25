using System.Numerics;
using Engine.Cli;
using Engine.Core;
using Engine.Direct3D11;
using Engine.ThreeD;
using Engine.Windows;
using Engine.Rendering;

namespace Skyway;

internal sealed class SkyView : IGameView<SkyGame, Drive>
{
    private const int Width = 1024, Height = 576;
    public static readonly Size Size = new(Width, Height + 60);
    public static readonly RectangleF Pause = new(878, 21, 124, 40);
    private static readonly Color Ink = Color.FromArgb(22, 29, 59);
    private static readonly Color Mint = Color.FromArgb(92, 255, 228);
    private static readonly Color Honey = Color.FromArgb(255, 218, 91);
    private static readonly Mesh3D Cylinder = Mesh3D.Column(16);
    private static readonly Mesh3D Cliff = Mesh3D.Column(7, 2.3f);
    private static readonly Mesh3D Pine = Mesh3D.Column(7, 0);
    private static readonly Mesh3D Hill = Mesh3D.Column(9, .18f);
    private static readonly Mesh3D Disc = Mesh3D.Column(56);
    private readonly IRenderer3D _renderer;
    public object Info { get; }
    private readonly PixelSurface _surface = new(Width, Height);
    private readonly Font _title = new("Segoe UI", 26, FontStyle.Bold | FontStyle.Italic, GraphicsUnit.Pixel);
    private readonly Font _label = new("Malgun Gothic", 16, FontStyle.Bold, GraphicsUnit.Pixel);
    private readonly Font _digits = new("Consolas", 21, FontStyle.Bold, GraphicsUnit.Pixel);

    private SkyView(IRenderer3D renderer, object info)
    {
        _renderer = renderer;
        _renderer.CullBackFaces = true;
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
                var gpu = new ShaderRenderer3D(Width, Height, driver, File.ReadAllText(file), Path.GetFileName(file))
                {
                    FogDensity = .017f, Ambient = .63f
                };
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
        FrameRenderer.Draw(g, _frame, name =>
        {
            if (name != "scene3d") throw new InvalidOperationException($"Unknown sprite '{name}'.");
            RenderScene(game);
            return _surface.Upload(_renderer.Pixels);
        }, text => text.Font switch
        {
            SkyFrame.TitleFace => _title,
            "Malgun Gothic" => _label,
            "Consolas" => _digits,
            _ => null
        });
    }

    private void RenderScene(SkyGame game)
    {
        var camera = game.Camera;
        if (_renderer is ShaderRenderer3D gpu) gpu.TimeSeconds = (float)game.Tick / game.TickRate;
        _renderer.Begin(camera, 0x79bbfa, 0xffd3c4);
        DrawSky(camera.Position);
        DrawDeck();
        foreach (var wall in game.World.Read<Box3D>())
        {
            // Keep a visible edge for reversing when a wall would obstruct the camera.
            float lift = Math.Clamp(1.8f + game.Player.Center.Z - wall.Center.Z, .23f, 1);
            DrawWall(wall, lift);
        }
        DrawGate(game.Gate, game.Collected == game.Total, game.Tick);
        foreach (var core in game.World.Read<PowerCore>())
            if (!core.Taken) DrawCore(core.Position, game.Tick);
        DrawPilot(game.Player, game.Tick);
    }

    private void DrawBaseline(Graphics g, SkyGame game, bool paused, PointF? pointer, bool muted)
    {
        RenderScene(game);
        _surface.Draw(g, _renderer.Pixels, new(0, 0, Width, Height));
        DrawHud(new Canvas2D(g), game, paused, pointer, muted);
    }

    private void Shape(Mesh3D mesh, Vector3 at, Vector3 size, int color, float yaw = 0, bool lit = true)
    {
        var model = Matrix4x4.CreateScale(size);
        if (yaw != 0) model *= Matrix4x4.CreateRotationY(yaw);
        model.Translation = at;
        _renderer.Draw(mesh, model, color, lit);
    }

    private void Box(Vector3 at, Vector3 size, int color, bool lit = true, float yaw = 0) =>
        Shape(Mesh3D.Box, at, size, color, yaw, lit);

    private void DrawSky(Vector3 eye)
    {
        var horizon = new Vector3(eye.X * .8f, 0, eye.Z * .88f);
        _renderer.Draw(Disc, Matrix4x4.CreateScale(12, .2f, 12) * Matrix4x4.CreateRotationX(MathF.PI / 2) *
            Matrix4x4.CreateTranslation(horizon + new Vector3(16, 4, -73)), 0xfff4c5, false);
        for (int i = -7; i <= 7; i++)
        {
            float h = 16 + (i * i * 13 % 9);
            Shape(Hill, horizon + new Vector3(i * 9, -13, -51 + i * i % 7), new(18, h, 18), 0xabbee9);
            Shape(Hill, horizon + new Vector3(i * 8 + 1, -16, -40), new(16, h + 2, 14), 0x91abdc);
        }
        for (int i = 0; i < 28; i++)
        {
            var p = new Vector3((i % 2 == 0 ? 1 : -1) * (10 + i * 11 % 24), i * 7 % 10 - 8, -i * 31 % 50 - 2);
            Box(p, new(12, 1.2f, 5), 0xe1e7ff, false);
            Box(p + new Vector3(1, .75f, 0), new(7, 1.1f, 4), 0xfff2ed, false);
            Box(p + new Vector3(2, 1.4f, 0), new(3, .7f, 3), 0xfff9f0, false);
        }
        for (int i = 0; i < 12; i++)
        {
            int side = i % 2 == 0 ? -1 : 1;
            float size = 3 + i * 17 % 4;
            var center = new Vector3(side * (8 + i * 17 % 5), -2 + i * 13 % 5, -i * 4 + 1);
            Shape(Cliff, center - Vector3.UnitY * 3, new(size / 2.45f, 6, size / 2.45f), 0x63588f);
            Shape(Mesh3D.Diamond, center - Vector3.UnitY * 6, new(size * .43f, 2.8f, size * .43f), 0x534777);
            Shape(Cylinder, center, new(size, .48f, size), 0x64e0bf);
            for (int tree = -1; tree <= 1; tree++)
            {
                var p = center + new Vector3(tree * size * .21f, .3f, tree == 0 ? -.6f : .5f);
                float h = (tree == 0 ? 3.3f : 2.1f) + .2f * tree;
                Box(p + Vector3.UnitY * .4f, new(.2f, .85f, .2f), 0x69436e);
                Shape(Pine, p + Vector3.UnitY * h * .54f, new(1.35f, h * .73f, 1.35f), 0x078d95);
                Shape(Pine, p + Vector3.UnitY * h * .78f, new(1, h * .64f, 1), 0x40dbb8);
            }
        }
    }

    private void DrawDeck()
    {
        Box(SkyGame.Deck.Center - Vector3.UnitY * .1f, SkyGame.Deck.Size, 0x202748);
        for (int row = 0; row < 18; row++)
        {
            float z = 3 - row * 2;
            for (int col = -2; col <= 2; col++)
            {
                int color = Math.Abs(col) == 2 ? 0x39507b : (row + col) % 2 == 0 ? 0x576a9b : 0x516492;
                Box(new(col * 2, -.06f, z), new(1.97f, .12f, 1.97f), color);
            }
            for (int side = -1; side <= 1; side += 2)
            {
                Box(new(4.8f * side, .01f, z), new(.15f, .03f, 1.88f), 0x58fbe5, false);
                Box(new(3 * side, .01f, z), new(.05f, .03f, 1.97f), 0x94a6ce, false);
                Box(new(4.52f * side, .01f, z), new(.12f, .03f, .38f), 0xfef4cf, false, side * -.55f);
                if (row % 3 == 0)
                    Box(new(.23f * side, .01f, z), new(.6f, .025f, .16f), 0x9caed6, false, side * -.55f);
            }
        }
    }

    private void DrawWall(Box3D wall, float lift)
    {
        var p = wall.Center - Vector3.UnitY * (1 - lift) * 1.35f;
        Box(p, wall.Size, 0xed4957);
        Box(p + new Vector3(0, .54f, 0), new(wall.Size.X + .04f, .2f, 1.05f), 0xff8454);
        Box(p + new Vector3(0, -.49f, 0), new(wall.Size.X + .03f, .22f, 1.05f), 0x2a2c53);
        int n = Math.Max(1, (int)(wall.Size.X / .75f));
        for (int i = 0; i < n; i++)
        {
            var pos = p + new Vector3(wall.Size.X * ((i + .5f) / n - .5f), 0, .51f);
            _renderer.Draw(Mesh3D.Box, Matrix4x4.CreateScale(.21f, .65f, .04f) *
                Matrix4x4.CreateRotationZ(-.53f) * Matrix4x4.CreateTranslation(pos), 0xffdd9a, false);
        }
    }

    private void DrawCore(Vector3 p, long tick)
    {
        float angle = tick * .042f + .42f;
        Shape(Cylinder, new(p.X, .02f, p.Z), new(1.25f, .025f, 1.25f), 0xffc748, 0, false);
        Shape(Cylinder, new(p.X, .04f, p.Z), new(1.09f, .03f, 1.09f), 0x34335d);
        var center = p + Vector3.UnitY * (.18f + .12f * MathF.Sin(angle * 1.5f));
        var shader = _renderer as ShaderRenderer3D;
        if (shader != null) shader.Material = new(.5f, .22f, .065f, 4);
        Shape(Mesh3D.Diamond, center, new(1, 1.42f, 1), 0xffd62a, angle);
        Shape(Mesh3D.Diamond, center + Vector3.UnitY * .28f, new(.66f, .94f, .66f), 0xfff285, angle);
        if (shader != null) shader.Material = default;
        for (int i = 0; i < 5; i++)
        {
            float a = angle + i * MathF.Tau / 5;
            var spark = new Vector3(.72f * MathF.Cos(a), .42f * MathF.Cos(angle + 2 * i), .64f * MathF.Sin(a));
            Shape(Mesh3D.Diamond, center + spark, new(.085f, .2f, .085f), 0xffffaa, angle, false);
        }
    }

    private void DrawGate(Vector3 gate, bool open, long tick)
    {
        var center = gate - Vector3.UnitY * .5f;
        int signal = open ? 0x5bffe3 : 0xffba41;
        foreach (int side in new[] { -1, 1 })
        {
            Box(center + new Vector3(side * 1.9f, 2, 0), new(.5f, 4, .7f), 0x28305b);
            Box(center + new Vector3(side * 1.72f, 2, .39f), new(.14f, 4, .09f), signal, false);
        }
        Box(center + new Vector3(0, 4, 0), new(4.3f, .6f, .7f), 0x394271);
        Box(center + new Vector3(0, 3.76f, .39f), new(3.58f, .14f, .09f), signal, false);
        Shape(Mesh3D.Diamond, center + new Vector3(0, 4.1f, .5f), new(.95f, 1.2f, .5f), signal, tick * .025f);
        for (int x = -3; x <= 3; x++)
            for (int i = 0; i <= 1; i++)
                Box(center + new Vector3(x * .45f, .016f, i * .45f), new(.45f, .025f, .45f),
                    (x + i) % 2 == 0 ? 0xffffff : 0x22264d, false);
    }

    private void DrawPilot(BoxBody3D pilot, long tick)
    {
        var p = pilot.Center - Vector3.UnitY * .5f;
        float walk = pilot.Velocity.X != 0 || pilot.Velocity.Z != 0 ? MathF.Sin(tick * .34f) : 0;
        if (p.Y >= 0) Shape(Cylinder, p + Vector3.UnitY * .04f, new(1.12f, .025f, .78f), 0x252744, 0, false);
        p.Y += MathF.Abs(walk) * .05f;
        foreach (int side in new[] { -1, 1 })
        {
            var boot = p + new Vector3(side * .18f, .16f + Math.Max(0, side * walk) * .15f, side * walk * .2f);
            Box(boot, new(.25f, .26f, .36f), 0x182645);
            Box(boot + Vector3.UnitY * .06f, new(.28f, .16f, .37f), 0xfcfaf1);
            Box(p + new Vector3(side * .4f, .55f, -side * walk * .16f), new(.2f, .35f, .29f), 0xff6e3d);
            Box(p + new Vector3(side * .4f, .37f, -side * walk * .16f), new(.18f, .16f, .21f), 0x172845);
            Box(p + new Vector3(side * .43f, 1, 0), new(.13f, .24f, .28f), 0xff7940);
        }
        Box(p + new Vector3(0, .52f, 0), new(.58f, .58f, .43f), 0xfff3da);
        Box(p + new Vector3(0, .54f, .27f), new(.44f, .42f, .23f), 0xe34539);
        Box(p + new Vector3(0, .54f, .4f), new(.32f, .25f, .045f), 0x1d2843);
        Box(p + new Vector3(0, .55f, .44f), new(.22f, .08f, .04f), 0x60ffee, false);
        Box(p + new Vector3(0, 1.01f, 0), new(.78f, .52f, .62f), 0xfff6e5);
        Box(p + new Vector3(0, .99f, .31f), new(.67f, .26f, .06f), 0x152245);
        for (int i = -1; i <= 1; i += 2)
            Box(p + new Vector3(i * .155f, .99f, .35f), new(.07f, .115f, .02f), 0x65ffee, false);
        Box(p + new Vector3(.24f, 1.41f, 0), new(.038f, .32f, .038f), 0x1c2c55);
        Shape(Mesh3D.Diamond, p + new Vector3(.24f, 1.6f, 0), new(.17f, .22f, .17f), 0xff633f);
    }

    private void DrawHud(Canvas2D ui, SkyGame game, bool paused, PointF? pointer, bool muted)
    {
        ui.Fill(new(22, 21, 188, 40), Ink);
        ui.Fill(new(22, 21, 6, 40), Mint);
        ui.Label("SKYWAY", new(29, 20, 132, 40), _title, Color.White);
        ui.Label("01", new(157, 21, 44, 40), _digits, Mint);
        ui.Fill(new(706, 21, 164, 40), Ink);
        ui.Label($"CORE  {game.Collected} / {game.Total}", new(706, 21, 164, 40), _digits, Honey);
        ui.Button(game.Finished ? "다시 시작" : paused ? "계속하기" : "일시정지  P", Pause, _label, Mint, Ink, pointer);
        ui.Fill(new(0, Height, Width, 60), Ink);
        ui.Bar(new(0, Height - 4, Width, 4), (float)game.Collected / game.Total, Mint, Color.FromArgb(54, 65, 106));
        ui.Label(game.Collected == game.Total ? "관문이 열렸습니다. 결승선으로 이동하세요." : "황금 코어를 모두 모아 관문에 도착하세요.",
            new(24, Height, 450, 60), _label, Color.White, StringAlignment.Near);
        ui.Label($"WASD / 방향키   이동      R   재시작      M   소리 {(muted ? "꺼짐" : "켜짐")}      ESC   종료",
            new(430, Height, Width - 456, 60), _label, Mint, StringAlignment.Far);
        if (!paused && !game.Finished) return;
        ui.Fill(new(0, 0, Width, Height), Color.FromArgb(92, 12, 15, 38));
        ui.Fill(new(306, 223, 412, 130), Ink);
        ui.Fill(new(306, 223, 412, 5), game.Status == Flight.Fell ? Color.Coral : Mint);
        ui.Label(game.Status switch { Flight.Won => "FLIGHT COMPLETE", Flight.Fell => "OFF COURSE", _ => "PAUSED" },
            new(306, 241, 412, 50), _title, Honey);
        ui.Label(paused ? "P 키를 눌러 계속하기" : "R 키를 눌러 다시 시작", new(306, 288, 412, 42), _label, Color.White);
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
