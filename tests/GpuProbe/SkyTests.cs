using System.Numerics;
using Engine.Core;
using Engine.Gpu;
using Engine.Rendering;
using Engine.ThreeD;
using Skyway;
using Sunpost;
using static SDL3.SDL;

internal static class SkyTests
{
    const int W = SkyFrame.Width, H = SkyFrame.Height;
    static readonly int[] Ticks = [0, 100, 190, 380];

    static void Check(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }

    static SkyGame Game(int tick)
    {
        var game = SkyGame.Load("samples/Skyway/data/level.json");
        foreach (var part in Replay<Drive>.Read("samples/Skyway/data/win.json").Inputs)
            for (int i = 0; i < part.Ticks && game.Tick < tick; i++) game.Step(part.Input);
        return game;
    }

    static Frame2D Sprite(int w, int h) => Scenes.List(f =>
        f.Sprite("scene3d", new(0, 0, w, h), new(0, 0, w, h)), w, h);

    static void Bind(FrameDevice device, SkyGame game)
    {
        device.RegisterScene("scene3d", W, H, r => new SkyScene(r).Draw(game));
        var font = File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf");
        foreach (string face in new[] { SkyFrame.TitleFace, "Consolas", "Malgun Gothic" }) device.RegisterFont(face, font);
        device.AddFallbackFont(SkyFrame.TitleFace);
    }

    public static void FullFrame(string output)
    {
        using var device = new FrameDevice();
        var game = Game(190);
        Bind(device, game);
        var f = new Frame2D();
        SkyFrame.Draw(game, f);
        f.End();
        File.WriteAllBytes(Path.Combine(output, "skyway.rgba"), device.Render(f).Rgba);
    }

    sealed class GateProbe : IRenderer3D
    {
        public int Width => W;
        public int Height => H;
        public bool CullBackFaces { get; set; }
        public ReadOnlySpan<int> Pixels => throw new InvalidOperationException();
        public void Begin(Camera3D camera, int skyTop, int skyBottom) { }
        public readonly List<float> PostTops = [];
        public float LintelBottom = float.NaN;

        public void Draw(Mesh3D mesh, Matrix4x4 model, int color, bool lit = true)
        {
            if (color == 0x28305b) PostTops.Add(model.M42 + model.M22 * .5f);
            if (color == 0x394271) LintelBottom = model.M42 - model.M22 * .5f;
        }
    }

    public static void Record(string output)
    {
        var gate = new GateProbe();
        new SkyScene(gate).Draw(Game(190));
        Check(gate.PostTops.Count == 2 && gate.PostTops.All(y => MathF.Abs(y - gate.LintelBottom) < .00001f),
            "gate posts and lintel must meet without coplanar overlap");
        SmallScenes();
        using var gpu = new FrameDevice();
        var game = Game(0);
        bool legacy = false;
        gpu.RegisterScene("scene3d", W, H, r => new SkyScene(r, legacy).Draw(game));
        var f = Sprite(W, H);
#if WINDOWS
        using var warp = new Engine.Direct3D11.ShaderRenderer3D(W, H, Engine.Direct3D11.ShaderDriver.Warp);
        ShadowProbe.CheckSettings(warp);
        IRenderer3D settings = warp;
        var originalSun = warp.LightDirection;
        settings.SunDirection = Vector3.UnitZ;
        Check(warp.LightDirection == Vector3.UnitZ, "D3D11 sun direction");
        warp.LightDirection = originalSun;
        Check(settings.SunDirection == originalSun, "D3D11 light direction");
#endif
        foreach (int tick in Ticks)
        {
            game = Game(tick);
            string hash = game.StateHash();
            var pixels = gpu.Render(f).Rgba;
            File.WriteAllBytes(Path.Combine(output, $"scene-{tick}.rgba"), pixels);
#if WINDOWS
            void WriteWarp(string label)
            {
                new SkyScene(warp, legacy).Draw(game);
                var reference = new byte[pixels.Length];
                int i = 0;
                foreach (int argb in warp.Pixels)
                {
                    reference[i++] = (byte)(argb >> 16);
                    reference[i++] = (byte)(argb >> 8);
                    reference[i++] = (byte)argb;
                    reference[i++] = 255;
                }
                File.WriteAllBytes(Path.Combine(output, $"{label}-{tick}.rgba"), reference);
            }
            WriteWarp("warp");
            // Also compare the exact original desktop geometry on both Windows backends.
            legacy = true;
            WriteWarp("legacy-warp");
            File.WriteAllBytes(Path.Combine(output, $"legacy-scene-{tick}.rgba"), gpu.Render(f).Rgba);
            legacy = false;
#endif
            Check(hash == game.StateHash(), "3D draw changed simulation");
        }
    }

    static void SmallScenes()
    {
        using var gpu = new FrameDevice();
        var camera = new Camera3D(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 2);
        var tri = new Mesh3D([new(-1,-1,0), new(1,-1,0), new(0,1,0)], [0,1,2]);
        var reverse = new Mesh3D(tri.Positions.ToArray(), [0,2,1]);
        Action<IRenderer3D> draw = null!;
        gpu.RegisterScene("scene3d", 100, 100, r =>
        {
            r.CullBackFaces = true;
            r.Material = default;
            r.FogDensity = 0;
            r.TimeSeconds = 0;
            draw(r);
        });
        var list = Sprite(100, 100);
        byte[] Render(Action<IRenderer3D> action)
        {
            draw = action;
            return gpu.Render(list).Rgba;
        }
        static int At(byte[] image, int x = 50, int y = 50)
        {
            int i = (y * 100 + x) * 4;
            return image[i] << 16 | image[i + 1] << 8 | image[i + 2];
        }
        var front = Matrix4x4.CreateTranslation(0, 0, -2);
        var image = Render(r =>
        {
            r.Begin(camera, 0xff0000, 0x0000ff);
            r.Draw(tri, front, 0x00ff00, false);
            r.Draw(tri, Matrix4x4.CreateTranslation(0,0,-3), 0xffffff, false);
            r.Draw(reverse, Matrix4x4.CreateTranslation(0,0,-1), 0xffffff, false);
            r.Draw(tri, Matrix4x4.CreateTranslation(0,0,1), 0xffffff, false);
        });
        Check(At(image) == 0x00ff00 && At(image, 32, 69) == 0x00ff00 && At(image, 32, 31) != 0x00ff00,
            "triangle orientation, depth and back face");
        Check(At(image, 0, 0) > 0xf00000 && At(image, 0, 99) < 0x040100, "sky direction");
        image = Render(r =>
        {
            r.Begin(camera, 0, 0);
            r.Draw(tri, Matrix4x4.CreateTranslation(1.99f, 0, -2), 0xff6600, false);
            r.Draw(tri, Matrix4x4.CreateTranslation(0, 0, 2), 0xffffff, false);
        });
        Check(At(image, 99, 50) == 0xff6600 && At(image) == 0, "clip and behind camera");
        byte[] Lit(float fog, float time) => Render(r =>
        {
            r.TimeSeconds = time;
            r.FogDensity = fog;
            r.Material = new(0, 0, .5f, 1);
            r.Begin(camera, 0, 0);
            r.Draw(tri, Matrix4x4.CreateScale(10, 7, 3) * Matrix4x4.CreateTranslation(0, 0, -20), 0xffffff);
        });
        image = Lit(0, 0);
        Check(At(image) >> 16 is >= 180 and <= 190 && At(image, 65, 50) == 0, "scaled normal");
        Check(At(Lit(.5f, 0)) >> 16 < 5, "fog");
        Check(At(Lit(0, MathF.PI / 2), 65, 50) != 0, "animated material");
        Console.WriteLine("Mesh depth, orientation, clip, culling, scale, fog and time passed");
    }

    public static void Compare(string root)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "gpu-diff"));
        bool valid = true;
        foreach (int tick in Ticks)
        {
            byte[] Read(string os, string kind) =>
                File.ReadAllBytes(Path.Combine(root, os + "-traces", "gpu", $"{kind}-{tick}.rgba"));
            var windows = Read("windows", "scene");
            Delta("warp", Read("windows", "warp"), windows);
            Delta("legacy", Read("windows", "legacy-warp"), Read("windows", "legacy-scene"));
            Delta("drivers", windows, Read("linux", "scene"));

            void Delta(string label, byte[] reference, byte[] actual)
            {
                Check(reference.Length == W * H * 4 && actual.Length == reference.Length, "3D dimensions");
                var diff = new byte[reference.Length];
                int changed = 0, large = 0, worst = 0, flat = 0;
                for (int y = 0, i = 0; y < H; y++)
                for (int x = 0; x < W; x++, i += 4)
                {
                    int delta = 0;
                    for (int channel = 0; channel < 4; channel++)
                        delta = Math.Max(delta, Math.Abs(reference[i + channel] - actual[i + channel]));
                    diff[i + 3] = 255;
                    if (delta == 0) continue;
                    changed++;
                    worst = Math.Max(worst, delta);
                    diff[i] = (byte)Math.Min(255, 16 * delta);
                    if (delta > 2) large++;
                    // Only the reference defines edges. Cover a one-pixel rasterization footprint.
                    bool edge = false;
                    for (int dy = Math.Max(-1, -y); dy <= Math.Min(1, H - 1 - y); dy++)
                    for (int dx = Math.Max(-1, -x); dx <= Math.Min(1, W - 1 - x); dx++)
                    for (int c = 0; c < 3; c++)
                        if (Math.Abs(reference[i + c] - reference[i + (dx + W * dy) * 4 + c]) > 2) edge = true;
                    if (!edge) flat = Math.Max(flat, delta);
                }
                using var stream = File.Create(Path.Combine(directory.FullName, $"scene-{label}-{tick}.png"));
                Engine.Gpu.Png.Write(stream, W, H, diff);
                Console.WriteLine($"scene {tick} {label}: max {worst}, changed {changed}/{W*H} " +
                    $"({100.0*changed/(W*H):F4}%), >2 {large}, flat max {flat}");
                valid &= flat <= 2 && large <= W * H / 200;
            }
        }
        Check(valid, "3D color or edge error");
    }

    public static void RunWindow()
    {
        var city = CourierGame.Load("samples/Sunpost/data/level.json");
        var motion = new CityMotion();
        for (int i = 0; i < 65; i++) city.Step(new(1, false));
        motion.Remember(city);
        var at = city.Player.Center;
        var center = city.Camera.Center;
        city.Step(new(1, false));
        string original = city.StateHash();
        Check(at != city.Player.Center && center != city.Camera.Center, "choose a moving tick");
        foreach (float t in new[] { 0f, .25f, .5f, .75f, 1f })
        {
            var f = new Frame2D();
            CityFrame.Draw(city, f, motion: motion, fraction: t);
            f.End();
            var sprite = Enumerable.Range(0, f.Count).Select(i => f[i]).Single(c => c.Image == "courier");
            var expected = Vector2.Lerp(at, city.Player.Center, t);
            var camera = Vector2.Lerp(center, city.Camera.Center, t);
            Check(Math.Abs(sprite.Box.X + 10 - expected.X) < .001 && Math.Abs(sprite.World.M31 / 3 + camera.X - 160) < .001,
                "courier and camera must use one fraction");
            Check(city.StateHash() == original, "interpolation changed state");
        }
        var cityFrame = new Frame2D();
        CityFrame.Draw(city, cityFrame);
        cityFrame.End();
        Match(cityFrame, d =>
        {
            d.RegisterImage("courier", 100, 20, CourierArt.Rgba());
            byte[] font = File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf");
            foreach (string face in new[] { "Malgun Gothic", "Segoe UI", "Consolas" }) d.RegisterFont(face, font);
        }, false);
        Check(city.StateHash() == original, "uninterpolated render changed state");
        city.Player.Center += new Vector2(50, 0);
        Check(motion.Sample(city, .5).Player == city.Player.Center, "courier teleport");
        var game = Game(190);
        var frame = new Frame2D();
        SkyFrame.Draw(game, frame);
        frame.End();
        Match(frame, d => Bind(d, game), true);
    }

    static void Match(Frame2D frame, Action<FrameDevice> load, bool sky)
    {
        using var surface = new WindowSurface("Game", new(320, 240), false, Console.WriteLine, load);
        using var reference = new FrameDevice();
        load(reference);
        void Compare()
        {
            SyncWindow(surface.Handle);
            for (int i = 0; i < 250; i++)
            {
                PumpEvents();
                if (surface.Present(frame, true, out var displayed))
                {
                    var pixels = reference.Render(frame, displayed!.Width, displayed.Height);
                    Check(pixels.Rgba.AsSpan().SequenceEqual(displayed.Rgba), "game window vs render");
                    return;
                }
                Delay(8);
            }
            throw new Exception("No game window");
        }
        Compare();
        if (!sky) return;
        surface.Invalidate();
        Compare();
        Check(SetWindowSize(surface.Handle, 421, 307), "resize");
        Compare();
        surface.ToggleFullscreen();
        Compare();
        surface.ToggleFullscreen();
        Compare();
        long Draw(int count)
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            long until = Environment.TickCount64 + 300000;
            for (int i = 0; i < count;)
            {
                while (PollEvent(out _)) { }
                if (surface.Present(frame)) i++;
                else Delay(1);
                Check(Environment.TickCount64 < until, "SKYWAY presentation timeout");
            }
            return (GC.GetAllocatedBytesForCurrentThread() - start) / count;
        }
        Draw(60);
        long first = Draw(1800), last = Draw(1800);
        Console.WriteLine($"SKYWAY 3600 frames, bytes/frame {first}, {last}");
        Check(last <= first + 32, "3D allocation growth");
    }
}
