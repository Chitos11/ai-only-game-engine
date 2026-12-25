using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using SDL;
using static SDL.SDL3;

static unsafe class Program
{
    public static string Safe(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "No device diagnostic available";
        string first = message.Split(['\n', '\r'])[0];
        return Regex.Replace(first, @"(?:[A-Za-z]:)?[/\\]\S+", "[path]");
    }

    static int Main(string[] args)
    {
        try
        {
            var options = new Dictionary<string, string>();
            for (int i = 1; i < args.Length; i += 2)
                if (i + 1 == args.Length || !options.TryAdd(args[i], args[i+1]) ||
                    args[i] is not ("--backend" or "--driver" or "--out" or "--sprites" or "--seconds" or "--vsync" or "--variant"))
                    throw new ArgumentException("Invalid option");
            var result = Run(args.FirstOrDefault() ?? "", options);
            Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            return 0;
        }
        catch (Exception ex)
        {
            int line = Shaders.Line(ex.Message);
            string message = line > 0 ? $"Sprite.hlsl:{line}: shader compilation error" :
                ex is IOException or UnauthorizedAccessException ? "Cannot read or write file" : Safe(ex.Message);
            Console.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message, line }));
            return 2;
        }
        finally { SDL_Quit(); }
    }

    static object Run(string command, Dictionary<string, string> options)
    {
        if (command == "probe") return Session.Probe();
        if (command == "verify") return Session.Verify();
        string backend = options.GetValueOrDefault("--backend", "sdl");
        string driver = options.GetValueOrDefault("--driver",
            backend == "d3d11" ? "warp" : OperatingSystem.IsWindows() ? "direct3d12" : "vulkan");
        string variant = options.GetValueOrDefault("--variant", "normal");
        if (command == "compile")
        {
            var code = Shaders.Compile(driver, variant);
            return new { ok = true, driver, vertexBytes = code.Vertex.Length, fragmentBytes = code.Fragment.Length, compileMs = code.Ms };
        }
        if (command is not ("capture" or "measure")) throw new ArgumentException("Expected probe, verify, compile, capture or measure");
        int sprites = int.Parse(options.GetValueOrDefault("--sprites", command == "capture" ? "30" : "10000"));
        int seconds = int.Parse(options.GetValueOrDefault("--seconds", "10"));
        string vsync = options.GetValueOrDefault("--vsync", "off");
        if (sprites is < 2 or > 100000 || seconds is < 1 or > 300 || vsync is not ("off" or "on"))
            throw new ArgumentException("Expected 2..100000 sprites, 1..300 seconds, --vsync off or on");
        var scene = new Scene(sprites, variant == "order");
        Session.Check(SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_VIDEO));
        var window = command == "capture" ? null : Session.Window();
        try
        {
            using IRenderer renderer = backend switch
            {
                "sdl" when driver is "direct3d12" or "vulkan" => new Gpu(driver, variant, sprites, window, vsync == "on"),
#if WINDOWS
                "d3d11" when driver == "warp" => new Warp(variant, window, vsync == "on"),
#endif
                _ => throw new ArgumentException("Unsupported backend or driver")
            };
            if (command == "capture")
            {
                renderer.Frame(scene, 0);
                var pixels = renderer.Read();
                Png.Save(options["--out"], pixels);
                return new { ok = true, backend, driver, device = renderer.DeviceName, renderer.DrawCalls, renderer.CompileMs };
            }
            var times = new List<double>();
            for (int i = 0; i < 5; i++) { Session.Pump(); renderer.Frame(scene, i); }
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < seconds)
            {
                long before = Stopwatch.GetTimestamp();
                if (!Session.Pump()) throw new InvalidOperationException("Window closed");
                if (renderer.Frame(scene, times.Count)) times.Add(Stopwatch.GetElapsedTime(before).TotalMilliseconds);
            }
            if (times.Count == 0) throw new InvalidOperationException("No presentable frames");
            times.Sort();
            double Percentile(double n) => times[(int)Math.Ceiling(times.Count * n) - 1];
            using var process = Process.GetCurrentProcess();
            return new
            {
                ok = true, backend, driver, device = renderer.DeviceName, resolution = $"{Scene.Width}x{Scene.Height}",
                os = System.Runtime.InteropServices.RuntimeInformation.OSDescription, cpus = Environment.ProcessorCount,
                vsync, sprites, seconds, frames = times.Count, renderer.DrawCalls, renderer.CompileMs,
                medianMs = (times[(times.Count-1)/2] + times[times.Count/2]) / 2, p95Ms = Percentile(.95),
                p99Ms = Percentile(.99), memoryBytes = process.WorkingSet64
            };
        }
        finally { if (window != null) SDL_DestroyWindow(window); }
    }
}
