using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using static SDL.SDL3;
#if WINDOWS
using Vortice.DXGI;
#endif

sealed class Unavailable(string reason) : Exception(reason);

readonly record struct Adapter(string Name, string? Luid, string? Version, bool Software, bool Ambiguous)
{
    // Neither public API exposes a LUID. Resolve the same DXGI choice and verify its name.
    public static Adapter Identify(string driver, string name, string? version)
    {
        bool software = name.Contains("Microsoft Basic Render", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase);
#if WINDOWS
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory4>();
        bool Named(IDXGIAdapter1 a) => string.Equals(a.Description1.Description.TrimEnd('\0'), name,
            StringComparison.OrdinalIgnoreCase);
        Adapter Resolve(IDXGIAdapter1 a)
        {
            var desc = a.Description1;
            if (string.IsNullOrWhiteSpace(version) &&
                a.CheckInterfaceSupport(typeof(IDXGIDevice).GUID, out long v).Success)
                version = $"{(ushort)(v >> 48)}.{(ushort)(v >> 32)}.{(ushort)(v >> 16)}.{(ushort)v}";
            string id = $"{desc.Luid.HighPart:X8}{desc.Luid.LowPart:X8}";
            return new(name, id, version, software || desc.Flags.HasFlag(AdapterFlags.Software), !Named(a));
        }
        if (driver == "warp")
        {
            using var warp = factory.EnumWarpAdapter<IDXGIAdapter1>();
            return Resolve(warp);
        }
        if (driver == "direct3d12")
        {
            // SDL b733aef, D3D12_CreateDevice: preference index zero, or adapter zero on older DXGI.
            using var six = factory.QueryInterfaceOrNull<IDXGIFactory6>();
            if (six != null)
            {
                using var preferred = six.EnumAdapterByGpuPreference<IDXGIAdapter1>(0, GpuPreference.HighPerformance);
                return Resolve(preferred);
            }
            if (factory.EnumAdapters1(0, out var first).Success)
                using (first) return Resolve(first);
        }
        Adapter? match = null;
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            using (adapter)
            {
                if (!Named(adapter)) continue;
                var item = Resolve(adapter);
                if (match.HasValue && match.Value.Luid != item.Luid) return new(name, null, version, software, true);
                match = item;
            }
        }
        if (match.HasValue) return match.Value;
#endif
        return new(name, null, version, software, false);
    }

    public bool Matches(Adapter other) =>
        !Ambiguous && !other.Ambiguous && !string.IsNullOrWhiteSpace(Name) && Name != "unknown" &&
        string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase) && Luid == other.Luid;
}

sealed record Timing(string Backend, string Driver, [property: JsonIgnore] Adapter Card, float? RefreshHz,
    string Resolution, string Vsync, int Sprites, int Seconds, int Frames, int DrawCalls, double CompileMs,
    double MedianMs, double P95Ms, double P99Ms, long MemoryBytes, double MeanMs, double WaitMs,
    double OtherMs, string Shader)
{
    public bool Ok => true;
    public string Device => Card.Name;
    public string? Luid => Card.Luid;
    public string? DriverVersion => Card.Version;
    public bool Software => Card.Software;
    public bool Ambiguous => Card.Ambiguous;
    public string Os => System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    public int Cpus => Environment.ProcessorCount;
}

static class Comparison
{
    public static object Verify()
    {
        Adapter first = new("Example GPU", "01", "1.0", false, false);
        return new
        {
            ok = true, same = first.Matches(first),
            differentName = first.Matches(first with { Name = "Second GPU" }),
            differentId = first.Matches(first with { Luid = "02" }),
            ambiguous = first.Matches(first with { Ambiguous = true })
        };
    }

    public static void Run(string baseline, string? output)
    {
#if WINDOWS
        if (baseline is not ("hardware" or "warp")) throw new ArgumentException("Use hardware or warp");
        var clock = Stopwatch.StartNew();
        var cpu = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0",
            "ProcessorNameString", null)?.ToString()?.Trim();
        var results = new List<Timing>();
        var skipped = new Dictionary<string, string>();
        var modes = (from driver in new[] { baseline, "direct3d12", "vulkan" }
                     from vsync in new[] { "off", "on" } select (driver, vsync)).ToArray();
        Random.Shared.Shuffle(modes);
        void Skip(string driver, string reason)
        {
            skipped[driver] = Program.Safe(reason);
            Console.Error.WriteLine($"Skipping {driver}. {skipped[driver]}");
        }

        // Reverse the shuffled first pass to balance the early and late slots.
        for (int pass = 1; pass <= 2; pass++)
        {
            foreach (var (driver, vsync) in modes)
            {
                if (skipped.ContainsKey(driver)) continue;
                if (clock.Elapsed.TotalSeconds >= 150) { Skip(driver, "Time limit"); continue; }
                Console.Error.WriteLine($"Pass {pass}/2  {driver}  VSync {vsync}  1920x1080  10000 sprites");
                try
                {
                    string backend = driver == baseline ? "d3d11" : "sdl";
                    var row = (Timing)Program.Render(backend, driver, "normal", 10000, 3, vsync,
                        1920, 1080, dxbc: driver == "direct3d12");
                    results.Add(row);
                }
                catch (Unavailable e) { Skip(driver, e.Message); }
                catch (System.ComponentModel.Win32Exception e) when (driver == "vulkan" && e.NativeErrorCode == 2)
                {
                    Skip(driver, "Optional Vulkan requires dxc on PATH");
                }
                catch (InvalidOperationException e) when (driver != baseline) { Skip(driver, e.Message); }
                finally { SDL_QuitSubSystem(SDL.SDL_InitFlags.SDL_INIT_VIDEO); }
            }
            Array.Reverse(modes);
        }

        var reference = results.FirstOrDefault(r => r.Driver == baseline);
        bool Complete(string driver) => !skipped.ContainsKey(driver) && new[] { "off", "on" }.All(mode =>
            results.Count(r => r.Driver == driver && r.Vsync == mode) >= 2);
        bool Valid(string driver) => reference != null && Complete(baseline) && Complete(driver) &&
            results.Where(r => r.Driver == baseline || r.Driver == driver).All(r => reference.Card.Matches(r.Card));
        var comparisons = new[] { "direct3d12", "vulkan" }.Select(driver => new
        {
            driver, valid = Valid(driver),
            reason = !Complete(baseline) ? "No complete D3D11 baseline" :
                !Complete(driver) ? "Not measured" : !Valid(driver) ? "Different or ambiguous adapters" : null
        }).ToArray();
        bool valid = comparisons.Any(c => c.valid) && comparisons.Where(c => Complete(c.driver)).All(c => c.valid);
        var data = new { cpu, valid, comparisons, skipped, elapsedSeconds = clock.Elapsed.TotalSeconds, results };
        string file = output ?? $"platform-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json";
        using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(stream, data, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

        Console.WriteLine($"CPU {cpu}  |  1920x1080  |  10000 sprites  |  CPU times in ms");
        foreach (var r in results.DistinctBy(r => r.Driver))
            Console.WriteLine($"{r.Driver}  {r.Device}  driver {r.DriverVersion ?? "unknown"}  {r.RefreshHz} Hz");
        Console.WriteLine("D3D / SDL GPU  VSync   median      p95      p99     mean     wait    other    MiB");
        foreach (var r in results.OrderBy(r => r.Driver).ThenBy(r => r.Vsync))
            Console.WriteLine($"{r.Driver,-14} {r.Vsync,-5} {r.MedianMs,8:F2} {r.P95Ms,8:F2} {r.P99Ms,8:F2} {r.MeanMs,8:F2} {r.WaitMs,8:F2} {r.OtherMs,8:F2} {r.MemoryBytes/1048576d,6:F1}");
        foreach (var pair in comparisons)
            Console.WriteLine($"D3D11 vs {pair.driver}  {(pair.valid ? "valid" : "INVALID")}  {pair.reason}");
        Console.WriteLine($"Saved {Path.GetFileName(file)}");
#else
        throw new PlatformNotSupportedException("The direct D3D11 comparison requires Windows");
#endif
    }
}
