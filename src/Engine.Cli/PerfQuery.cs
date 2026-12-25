using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal static class PerfQuery
{
    private const int Limit = 10000;
    private const int Interval = 10;
    public const string InputError = "Check scene, replay and perf options. Use --ticks 0 to 10000.";
    public const string Description = "Headless CPU measurements after one warmup replay. Up to 10000 steps. " +
        "Every 10 ticks and at the end, measure snapshot plus hash and optional DrawFrame recording (no GPU). " +
        "Times in microseconds and mean managed bytes allocated on the current thread.";

    private sealed class Samples
    {
        private readonly List<long> _durations = [];
        private long _start, _before, _bytes;

        public void Start()
        {
            _before = GC.GetAllocatedBytesForCurrentThread();
            _start = Stopwatch.GetTimestamp();
        }

        public void Stop()
        {
            long elapsed = Stopwatch.GetTimestamp() - _start;
            _bytes += GC.GetAllocatedBytesForCurrentThread() - _before;
            _durations.Add(elapsed);
        }

        public object Summary()
        {
            _durations.Sort();
            int count = _durations.Count;
            double Us(int index) => count == 0 ? 0 : _durations[index] * 1_000_000d / Stopwatch.Frequency;
            return new
            {
                count,
                medianUs = (Us((count - 1) / 2) + Us(count / 2)) / 2,
                p95Us = Us((95 * count + 99) / 100 - 1),
                maxUs = Us(count - 1),
                allocatedBytes = count == 0 ? 0 : (double)_bytes / count
            };
        }
    }

    public static object Measure<TGame, TInput>(TGame game, Func<TInput> nextInput, long ticks,
        Action<TGame, Frame2D>? draw, ReplayDiagnostics diagnostics)
        where TGame : Simulation<TInput> where TInput : struct
    {
        if (ticks > Limit) throw new ArgumentException(InputError);
        var steps = new Samples();
        var snapshots = new Samples();
        var draws = new Samples();
        string? hash = null;
        bool canSave = true;

        void Record(TGame current, Frame2D frame)
        {
            draws.Start();
            draw!(current, frame);
            draws.Stop();
        }

        void Sample()
        {
            try
            {
                snapshots.Start();
                hash = game.StateHash();
                snapshots.Stop();
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException)
            {
                hash = null;
                canSave = false;
            }
            if (draw != null) FrameQuery.Record<TGame, TInput>(game, Record, hash);
        }

        while (game.Tick < ticks && !game.Finished)
        {
            var input = nextInput();
            steps.Start();
            game.Step(input);
            steps.Stop();
            if (game.Tick % Interval == 0) Sample();
        }
        if (game.Tick == 0 || game.Tick % Interval != 0) Sample();

        static bool Optimized(Assembly a) => a.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
        var engine = typeof(World).Assembly;
        var commit = engine.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+').LastOrDefault();
        bool optimized = Optimized(engine) && Optimized(game.GetType().Assembly);
        if (!optimized) diagnostics.Warn("optimized", "Debug build detected. Use Release for CPU comparisons.");
        var result = new Dictionary<string, object?>
        {
            ["ok"] = true, ["tick"] = game.Tick, ["finished"] = game.Finished,
            ["entities"] = game.World.Entities.Count, ["hash"] = hash,
            ["os"] = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" :
                OperatingSystem.IsMacOS() ? "macOS" : Environment.OSVersion.Platform.ToString(),
            ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["dotnet"] = Environment.Version.ToString(),
            ["engineCommit"] = commit is { Length: 40 } && commit.All(Uri.IsHexDigit) ? commit : "unknown",
            ["optimized"] = optimized, ["sampleEvery"] = Interval, ["step"] = steps.Summary()
        };
        if (canSave) result["snapshot"] = snapshots.Summary();
        else result["snapshotReason"] = "Game state could not be saved. Check type registration and format 1 compatibility.";
        if (draw != null) result["draw"] = draws.Summary();
        return result;
    }
}
