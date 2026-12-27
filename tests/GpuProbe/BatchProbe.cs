using System.Diagnostics;
using System.Numerics;
using Color = System.Drawing.Color;
using Engine.Gpu;
using Engine.Rendering;
using Engine.ThreeD;
using static SDL3.SDL;

// The same probe runs with the pinned pre-batching Engine.Gpu and the candidate.
// Record complete RGBA buffers, including the window's pre-presentation readback.
internal static class BatchProbe
{
    const int Width = 320, Height = 200;
    static readonly string[] Names = Enumerable.Range(0, 64).Select(i => $"slot{i}").ToArray();

    public static void CheckMode(bool expected)
    {
        using var device = new FrameDevice();
        if (device.DebugMode != expected) throw new InvalidDataException($"GPU debug expected {expected}");
        Console.WriteLine($"{device.Backend} debug={device.DebugMode}");
    }

    static void Register(FrameDevice device)
    {
        device.RegisterFont("Test", File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf"));
        for (int i = 0; i < Names.Length; ++i)
        {
            byte r = (byte)(i * 4), b = (byte)(255 - r);
            device.RegisterImage(Names[i], 2, 2,
                [r, 32, b, 128, b, 211, r, 255, 15, r, 90, 0, 53, b, r, 190]);
        }
    }

    static Frame2D Grid(int count, int images, bool withScene = false) => Scenes.List(f =>
    {
        using var group = f.Group(pixelated: true);
        for (int i = 0; i < count; ++i)
            f.Sprite(withScene && i == 0 ? "sky" : Names[i % images], new(0, 0, 2, 2),
                new(i % 128 * 2, i / 128 * 2, 2, 2));
    }, Width, Height);

    static Frame2D Mixed() => Scenes.List(f =>
    {
        f.Rectangle(new(10, 8, 260, 80), Color.RoyalBlue);
        f.Sprite(Names[0], new(0, 0, 2, 2), new(24, 16, 165, 96));
        f.Text("GPU 한글", new(45, 24, 180, 80), "Test", 28, Color.White);
        using (f.Group(pixelated: true))
        {
            f.Sprite(Names[31], new(0, 0, 2, 2), new(80, 48, 96, 100));
            f.Sprite(Names[0], new(0, 0, 2, 2), new(110, 64, 100, 96), flipX: true);
        }
        f.Ellipse(new(88, 72, 40, 40), Color.FromArgb(90, Color.Yellow));
        f.Sprite(Names[63], new(0, 0, 2, 2), new(125, 88, 90, 90));
    }, Width, Height);

    // Local comparison only. Include GPU completion and readback, using a fixed
    // frame so both devices process the same image regardless of their speed.
    public static void Timings()
    {
        byte[] font = File.ReadAllBytes("assets/fonts/NotoSansKR-Regular.otf");
        foreach (string name in new[] { "single", "alternating", "Relay", "Sunpost", "Skyway" })
        {
            using var device = new FrameDevice();
            var scene = new DesktopCheck.Scene(name);
            scene.Reset();
            scene.Register(device);
            foreach (string face in new[] { "Segoe UI", "Malgun Gothic", "Consolas" }) device.RegisterFont(face, font);
            device.AddFallbackFont("Segoe UI");
            for (int i = 0; i < 60; ++i) scene.Next();
            var samples = new double[21];
            for (int i = -5; i < samples.Length; ++i)
            {
                long start = Stopwatch.GetTimestamp();
                var frame = device.Render(scene.Frame, 1920, 1080);
                if (i >= 0) samples[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (frame.SkippedText != 0 || frame.MissingCodePoints.Count > 0)
                    throw new InvalidDataException("Incomplete benchmark frame " + name);
            }
            Array.Sort(samples);
            Console.WriteLine($"{device.DeviceName} {name} draws={device.LastDrawCalls} medianMs={samples[10]:F3}");
        }
    }

    public static void Run(string directory, string mode)
    {
        using var device = new FrameDevice();
        Register(device);
        using var window = new WindowSurface("Batch test", new(Width, Height), false, Console.WriteLine, Register);
        SyncWindow(window.Handle);
        void Compare(string name, Frame2D frame, int expected)
        {
            FramePixels? captured = null;
            for (int attempt = 0; attempt < 200; ++attempt)
            {
                PumpEvents();
                if (window.Present(frame, true, out captured)) break;
                Delay(8);
            }
            if (captured == null) throw new InvalidDataException("Window capture unavailable");
            var pixels = device.Render(frame, captured.Width, captured.Height);
            if (pixels.SkippedText != 0 || pixels.MissingFonts.Count != 0 || pixels.MissingCodePoints.Count != 0 ||
                !pixels.Rgba.AsSpan().SequenceEqual(captured.Rgba))
                throw new InvalidDataException($"Window mismatch or missing text in {name}");
            var path = Path.Combine(directory, $"{name}-{pixels.Width}x{pixels.Height}.rgba");
            if (mode == "record") File.WriteAllBytes(path, pixels.Rgba);
            else
            {
                if (mode == "compare" && !pixels.Rgba.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
                    throw new InvalidDataException($"Pixels changed in {name}");
                if (pixels.DrawCalls != expected || captured.DrawCalls != expected)
                    throw new InvalidDataException($"{name} expected {expected} draws, got {pixels.DrawCalls}/{captured.DrawCalls}");
            }
            Console.WriteLine($"{device.Backend} {name} draws={pixels.DrawCalls}");
        }

        Compare("full", Grid(4, 4), 1);
        Compare("overflow", Grid(5, 5), 2);
        Compare("reused", Grid(16, 4), 1);
        Compare("mixed", Mixed(), 1);
        Compare("single", Grid(10000, 1), 1);
        Compare("alternating", Grid(10000, 2), 1);
        Compare("cycle64", Grid(10000, 64), 2500);
        Compare("rollover", Grid(3073 * 4, 64), 3073);
        if (mode != "record") CheckPipelineBinds(device);
    }

    // The baseline DLL has no counter. Keep access in a candidate-only method.
    static void CheckPipelineBinds(FrameDevice device)
    {
        foreach (bool withScene in new[] { false, true })
        {
            if (withScene)
            {
                var camera = new Camera3D(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 2);
                device.RegisterScene("sky", 2, 2, r => r.Begin(camera, 0xff0000, 0x0000ff));
            }
            foreach (var (batches, expected) in new[] { (512, 1), (513, 2), (1024, 2), (1025, 3), (3073, 7), (0, 0) })
            {
                var pixels = device.Render(Grid(batches * 4, 64, withScene));
                int binds = device.Last2DPipelineBinds;
                Console.WriteLine($"{device.Backend} scene={withScene} batches={pixels.DrawCalls} binds={binds}");
                if (pixels.DrawCalls != batches || device.LastDrawCalls != batches + (withScene ? 1 : 0) ||
                    binds != expected)
                    throw new InvalidDataException($"Expected {expected} pipeline binds for {batches} 2D batches, got {binds}");
            }
        }
    }
}
