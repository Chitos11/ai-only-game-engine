using System.Diagnostics;
using Engine.Cli;
using Engine.Gpu;
using Engine.Rendering;

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidDataException(message);
}

static void Fails<T>(Action run, params string[] words) where T : Exception
{
    try { run(); }
    catch (T e) when (words.All(w => e.Message.Contains(w, StringComparison.OrdinalIgnoreCase))) { return; }
    throw new Exception("Expected " + typeof(T).Name + " with " + string.Join(", ", words));
}

// Run before any other mixer use. Retrying could hide a one-time allocation.
static void FirstVolumeChange()
{
    using var mixer = new SoundMixer(new Dictionary<string, string>());
    mixer.Add(Enumerable.Repeat(.5f, 2048).ToArray());
    var samples = new float[960];
    mixer.Levels.Effects = .75f;
    mixer.Mix(samples.AsSpan(0, 2));
    long before = GC.GetAllocatedBytesForCurrentThread();
    mixer.Levels.Effects = 0;
    mixer.Mix(samples);
    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
    Console.WriteLine($"First volume change allocated {bytes} bytes");
    Check(bytes == 0, $"First volume change allocated {bytes} bytes");
    Check(samples[0] is > 0 and < .375f && samples[^1] == 0, "Missing volume change");
}

if (args is ["shadows", var shadowDirectory])
{
    ShadowProbe.Run(shadowDirectory);
    return;
}

if (args is ["pbr", var pbrDirectory])
{
    PbrProbe.Run(pbrDirectory);
    return;
}

if (args is ["workers"])
{
    WorkerProbe.Run();
    return;
}

if (args is ["first-volume"])
{
    FirstVolumeChange();
    return;
}

if (args is ["batches", "check" or "record" or "compare", var batchDirectory])
{
    BatchProbe.Run(batchDirectory, args[1]);
    return;
}
if (args is ["debug-mode", var debugExpected])
{
    BatchProbe.CheckMode(bool.Parse(debugExpected));
    return;
}
if (args is ["batch-cost"])
{
    BatchProbe.Timings();
    return;
}
if (args is ["lifecycle"])
{
    WindowProbe.Lifecycle();
    return;
}

if (args is ["window"] or ["drive"])
{
    WindowProbe.Drive();
    if (args[0] == "window") WindowProbe.Run();
    return;
}
if (args is ["render", var directory])
{
    RenderProbe.Run(directory);
    return;
}
if (args is ["ui-text", var textDirectory])
{
    UiTextProbe.Record(textDirectory);
    return;
}
if (args is ["compare", var root])
{
    Comparison.ComparePlatforms(root);
    SkyTests.Compare(root);
    FontProbe.Compare(root);
    UiTextProbe.Compare(root);
    return;
}
if (args is ["missing"])
{
    Fails<InvalidOperationException>(() => new FrameDevice().Dispose(), "Vulkan");
    Console.WriteLine("Missing Vulkan driver diagnosed");
    return;
}

string output = args.Single();
FirstVolumeChange();
Directory.CreateDirectory(output);
FontProbe.Check();
UiTextProbe.Record(output);
SkyTests.Record(output);
var images = ImageData.Images();
var white = Scenes.List(f => f.Rectangle(new(0, 0, 160, 96), Color.White));
using (var device = new FrameDevice())
{
    Console.WriteLine($"GPU {device.Backend} SDL {device.Version}");
    Check(device.Version == 3004020, "SDL version");
    Check(device.Backend == (OperatingSystem.IsWindows() ? "direct3d12" : "vulkan"), "Unexpected backend");
    foreach (var (name, data) in images) device.RegisterImage(name, data.Width, data.Height, data.Pixels);
    Fails<ArgumentException>(() => device.RegisterImage("bad", 4, 4, new byte[6]));
    Fails<ArgumentException>(() => device.RegisterImage("tile", 1, 1, new byte[4]));
    var missing = Scenes.List(f =>
    {
        f.Rectangle(new(0, 0, 24, 24), Color.White);
        f.Sprite("absent", new(0, 0, 1, 1), new(0, 0, 12, 12));
    });
    Fails<InvalidOperationException>(() => device.Render(missing), "command 1", "absent");
    Fails<InvalidOperationException>(() => device.Render(Scenes.List(f =>
        f.Sprite("tile", new(2, 2, 3, 3), new(0, 0, 10, 10)))), "command 0", "tile");

    Pitch.Check(device);
    SpriteSampling.Check(device);
    foreach (var scene in Scenes.All())
    {
        var list = Scenes.WithoutText(scene.Frame);
        var first = device.Render(list, scene.Width, scene.Height);
        var second = device.Render(list, scene.Width, scene.Height);
        Check(first.SkippedText == 0 && first.Rgba.AsSpan().SequenceEqual(second.Rgba), "Repeated " + scene.Name);
        var text = device.Render(scene.Frame, scene.Width, scene.Height);
        Check(text.SkippedText == scene.Frame.Count - list.Count && first.Rgba.AsSpan().SequenceEqual(text.Rgba),
            "Text count or pixels " + scene.Name);
        Check(first.DrawCalls > 0 && first.Rgba.Length == scene.Width * scene.Height * 4, scene.Name);
        Console.WriteLine($"GPU scene {scene.Name} draws={first.DrawCalls} text={text.SkippedText}");
        Comparison.Record(output, scene, "gpu", first.Rgba);
        if (scene.Name == "bilinear")
        {
            var expected = SpriteSampling.Reference(scene, images["tile"]);
            SpriteSampling.CheckScene(first.Rgba, expected);
            Comparison.Record(output, scene, "cpu", expected);
        }
#if WINDOWS
        else Comparison.Record(output, scene, "gdi", Reference.Draw(list, scene.Width, scene.Height, images));
#endif
        if (scene.Name == "fit")
        {
            Check(first.Rgba.AsSpan(0, 4).SequenceEqual(new byte[] { 6, 10, 20, 255 }), "Letterbox");
            Check(first.Rgba[4 * 240 * 28 + 2] == 226 && first.Rgba[4 * 240 * 27 + 2] == 20, "Viewport fit");
        }
        if (scene.Name == "order")
        {
            foreach (string fault in new[] { "move", "swap", "clip" })
                Comparison.Record(output, scene, fault, device.Render(Scenes.Order(fault)).Rgba);
            // Replace source-over with additive blending over the overlap of both rectangles.
            var added = (byte[])first.Rgba.Clone();
            for (int y = 30; y < 75; ++y)
            for (int x = 45; x < 91; ++x)
            {
                int at = (y * 160 + x) * 4;
                added[at] = 255;
                added[at + 1] = (byte)(184 + 106 * 154 / 255);
                added[at + 2] = (byte)(22 + 226 * 154 / 255);
            }
            Comparison.Record(output, scene, "blend", added);
            var swapped = (byte[])first.Rgba.Clone();
            for (int i = 0; i < swapped.Length; i += 4) (swapped[i], swapped[i+2]) = (swapped[i+2], swapped[i]);
            Comparison.Record(output, scene, "channels", swapped);
        }
    }

    foreach (bool smooth in new[] { false, true })
    {
        var list = Scenes.List(f =>
        {
            using var style = f.Group(smooth: smooth);
            f.Rectangle(new(0, 0, 160, 96), Color.Black);
            f.Ellipse(new(7, 6, 80, 65), Color.White);
        });
        var pixels = device.Render(list).Rgba;
        Check(pixels.Where((v, i) => i % 4 == 0).Any(v => v is > 0 and < 255) == smooth, "Smooth");
    }
    var scaled = device.Render(Scenes.List(f =>
    {
        using var style = f.Group(pixelated: true);
        f.Sprite("tile", new(0, 0, 4, 4), new(0, 0, 160, 96), true, true);
    })).Rgba;
    var colors = images["tile"].Pixels.Chunk(4).Select(c => BitConverter.ToUInt32(c)).ToHashSet();
    Check(scaled.Chunk(4).All(c => colors.Contains(BitConverter.ToUInt32(c))) &&
        scaled.AsSpan(0, 4).SequenceEqual(new byte[] { 255, 255, 0, 255 }), "Pixelated or flipped");

    // The RGB of a fully transparent texel must not leak into an interpolated edge.
    device.RegisterImage("mask", 2, 1, [255, 0, 0, 255, 0, 255, 0, 0]);
    var edge = device.Render(Scenes.List(f =>
    {
        using var style = f.Group(smooth: false, pixelated: false);
        f.Sprite("mask", new(0, 0, 2, 1), new(0, 0, 160, 1));
    })).Rgba;
    // The two pixel centers on either side of the midpoint straddle 50% opacity.
    foreach (int x in new[] { 79, 80 })
        Check(edge[x * 4] is >= 129 and <= 132 && edge[x * 4 + 1] <= 6, "Transparent bilinear edge");

    var many = Scenes.List(f =>
    {
        using var style = f.Group(pixelated: true);
        for (int i = 0; i < 10000; ++i)
            f.Sprite("tile", new(0, 0, 4, 4), new(i % 100 * 4, i / 100 * 4, 4, 4));
    }, 400, 400);
    var result = device.Render(many);
    Check(result.DrawCalls == 1, "Identical sprites split");
    AllocationCheck.Zero(() =>
    {
        using var fresh = new FrameDevice();
        var tile = images["tile"];
        fresh.RegisterImage("tile", tile.Width, tile.Height, tile.Pixels);
        for (int i = 0; i < 20; ++i) fresh.Prepare(many, 400, 400);
        long[] times = new long[101];
        long startBytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < times.Length; ++i)
        {
            long start = Stopwatch.GetTimestamp();
            fresh.Prepare(many, 400, 400);
            times[i] = Stopwatch.GetTimestamp() - start;
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
        Array.Sort(times);
        Console.WriteLine($"GPU sprites=10000 draws={result.DrawCalls} medianUs={times[50]*1e6/Stopwatch.Frequency:F2} bytes={bytes/101d:F2}");
        return bytes;
    }, Console.WriteLine, test: "GpuProbe.Prepare(10000)");
    device.Dispose();
    Fails<ObjectDisposedException>(() => device.Render(white));
    Fails<ObjectDisposedException>(() => device.RegisterImage("one", 1, 1, new byte[4]));
}

FontProbe.Render(output, images);

for (int i = 0; i < 100; ++i)
{
    using var device = new FrameDevice();
    FontProbe.RegisterLifetime(device);
    Check(device.Render(white, 17, 17).Rgba[(8 * 17 + 8) * 4] == 255, "Recreation");
}
Console.WriteLine("GPU device lifetime passed 100 iterations");
