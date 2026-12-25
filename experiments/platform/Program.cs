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
                    args[i] is not ("--backend" or "--driver" or "--out" or "--sprites" or "--seconds" or "--vsync" or "--variant" or "--resolution"))
                    throw new ArgumentException("Invalid option");
            var result = Run(args.FirstOrDefault() ?? "", options);
            if (result is not null) Console.WriteLine(JsonSerializer.Serialize(result, JsonSerializerOptions.Web));
            return 0;
        }
        catch (Unavailable ex)
        {
            Console.WriteLine(JsonSerializer.Serialize(new { ok = true, skipped = true, reason = Safe(ex.Message) }));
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

    static object? Run(string command, Dictionary<string, string> options)
    {
        if (command == "verify-comparison") return Comparison.Verify();
        if (command == "compare")
        {
            Comparison.Run(options.GetValueOrDefault("--driver", "hardware"), options.GetValueOrDefault("--out"));
            return null;
        }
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
        if (command is not ("capture" or "measure")) throw new ArgumentException("Expected probe, verify, compile, capture, measure or compare");
        int sprites = int.Parse(options.GetValueOrDefault("--sprites", command == "capture" ? "30" : "10000"));
        int seconds = int.Parse(options.GetValueOrDefault("--seconds", "10"));
        string vsync = options.GetValueOrDefault("--vsync", "off");
        if (sprites is < 2 or > 100000 || seconds is < 1 or > 300 || vsync is not ("off" or "on"))
            throw new ArgumentException("Expected 2..100000 sprites, 1..300 seconds, --vsync off or on");
        var resolution = options.GetValueOrDefault("--resolution", "1920x1080").Split('x');
        if (resolution.Length != 2 || !int.TryParse(resolution[0], out int width) || !int.TryParse(resolution[1], out int height)
            || width is < 64 or > 8192 || height is < 64 or > 8192)
            throw new ArgumentException("Expected --resolution WIDTHxHEIGHT");
        bool capture = command == "capture";
        if (capture && options.ContainsKey("--resolution")) throw new ArgumentException("Capture has a fixed resolution");
        return Render(backend, driver, variant, sprites, seconds, vsync, capture ? Scene.Width : width,
            capture ? Scene.Height : height, capture ? options["--out"] : null);
    }

    internal static object Render(string backend, string driver, string variant, int sprites, int seconds,
        string vsync, int width, int height, string? output = null, bool dxbc = false)
    {
        var scene = new Scene(sprites, variant == "order", width, height);
        Session.Check(SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_VIDEO));
        var window = output != null ? null : Session.Window(width, height);
        try
        {
            using IRenderer renderer = backend switch
            {
                "sdl" when driver is "direct3d12" or "vulkan" => new Gpu(driver, variant, sprites, window, vsync == "on", width, height, dxbc),
#if WINDOWS
                "d3d11" when driver is "warp" or "hardware" =>
                    new D3D11Renderer(variant, window, vsync == "on", width, height, driver == "hardware"),
#endif
                _ => throw new ArgumentException("Unsupported backend or driver")
            };
            if (output != null)
            {
                renderer.Frame(scene, 0);
                var pixels = renderer.Read();
                Png.Save(output, pixels);
                return new { ok = true, backend, driver, device = renderer.DeviceName, renderer.DrawCalls, renderer.CompileMs };
            }
            var device = Adapter.Identify(driver, renderer.DeviceName, renderer.DriverVersion);
            if (driver == "hardware" && device.Software)
                throw new Unavailable("No hardware D3D11 adapter. Only a software device was returned.");
            var mode = SDL_GetCurrentDisplayMode(SDL_GetDisplayForWindow(window));
            float? refresh = mode == null || mode->refresh_rate <= 0 ? null : mode->refresh_rate;
            var times = new List<double>();
            long total = 0, waited = 0;
            for (int i = 0; i < 5; i++) { Session.Pump(); renderer.Frame(scene, i); }
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed.TotalSeconds < seconds)
            {
                long before = Stopwatch.GetTimestamp();
                if (!Session.Pump()) throw new InvalidOperationException("Window closed");
                if (!renderer.Frame(scene, times.Count)) continue;
                long ticks = Stopwatch.GetTimestamp() - before;
                if (renderer.WaitTicks < 0 || renderer.WaitTicks > ticks) throw new InvalidDataException("Invalid wait interval");
                total += ticks;
                waited += renderer.WaitTicks;
                times.Add(ticks * 1000d / Stopwatch.Frequency);
            }
            if (times.Count == 0) throw new InvalidOperationException("No presentable frames");
            times.Sort();
            double Percentile(double n) => times[(int)Math.Ceiling(times.Count * n) - 1];
            using var process = Process.GetCurrentProcess();
            double Mean(long ticks) => ticks * 1000d / Stopwatch.Frequency / times.Count;
            return new Timing(backend, driver, device, refresh, $"{width}x{height}", vsync, sprites, seconds,
                times.Count, renderer.DrawCalls, renderer.CompileMs,
                (times[(times.Count-1)/2] + times[times.Count/2]) / 2, Percentile(.95), Percentile(.99),
                process.WorkingSet64, Mean(total), Mean(waited), Mean(total - waited),
                dxbc || backend == "d3d11" ? "DXBC" : driver == "vulkan" ? "SPIR-V" : "DXIL");
        }
#if WINDOWS
        catch (Engine.Direct3D11.GraphicsUnavailableException e) when (driver == "hardware")
        {
            throw new Unavailable(e.Message);
        }
#endif
        finally { if (window != null) SDL_DestroyWindow(window); }
    }
}
