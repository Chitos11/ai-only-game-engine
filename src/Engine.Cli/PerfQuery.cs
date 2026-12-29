using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed class PerfQuery(Frame2D frame, bool warmup)
{
    private const int Limit = 10000;
    private const int Interval = 10;
    private const int WarmupSamples = 700;
    private static readonly TimeSpan ExtraWarmup = TimeSpan.FromSeconds(2);
    public const string Description = "Headless CPU measurements after a warmup replay. Up to 10000 steps. --from is the first measured tick (inclusive); earlier steps still run. " +
        "Short runs repeat the final warmup sample until 700 samples or 2 seconds of extra work. " +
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
                meanUs = count == 0 ? 0 : _durations.Average() * 1_000_000d / Stopwatch.Frequency,
                medianUs = (Us((count - 1) / 2) + Us(count / 2)) / 2,
                p95Us = Us((95 * count + 99) / 100 - 1),
                maxUs = Us(count - 1),
                allocatedBytes = count == 0 ? 0 : (double)_bytes / count
            };
        }
    }

    public object Measure<TGame, TInput>(TGame game, Func<TInput> nextInput, long ticks, long from,
        Action<TGame, Frame2D>? draw, ReplayDiagnostics diagnostics)
        where TGame : Simulation<TInput> where TInput : struct
    {
        if (ticks > Limit) throw new ArgumentException($"perf requires at most {Limit} ticks.");
        if (from > ticks) throw new ArgumentException("--from must not exceed the last tick.");
        var steps = new Samples();
        var snapshots = new Samples();
        var draws = new Samples();
        string? hash = null;
        bool canSave = true;
        int samples = 0;

        void Record(TGame current, Frame2D frame)
        {
            draws.Start();
            draw!(current, frame);
            draws.Stop();
        }

        void Sample()
        {
            samples++;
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
            if (draw != null) FrameQuery.Record<TGame, TInput>(game, Record, hash, frame);
        }

        // Preserve the original input timeline and ten-tick sample grid.
        while (game.Tick + 1 < from && !game.Finished) game.Step(nextInput());
        while (game.Tick < ticks && !game.Finished)
        {
            var input = nextInput();
            steps.Start();
            game.Step(input);
            steps.Stop();
            if (game.Tick % Interval == 0) Sample();
        }
        if (game.Tick < from) throw new ArgumentException("--from is past the end of the game.");
        if (game.Tick == 0 || game.Tick % Interval != 0) Sample();
        if (warmup)
        {
            // A short replay may call the expensive paths only once. Repeat the final
            // sample without advancing the game or the input cursor. Keep every guard.
            long start = Stopwatch.GetTimestamp();
            while (samples < WarmupSamples && Stopwatch.GetElapsedTime(start) < ExtraWarmup)
                Sample();
            return frame;
        }

        static bool Optimized(Assembly a) => a.GetCustomAttribute<DebuggableAttribute>()?.IsJITOptimizerDisabled != true;
        var engine = typeof(World).Assembly;
        var commit = engine.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+').LastOrDefault();
        bool optimized = Optimized(engine) && Optimized(game.GetType().Assembly);
        var result = new Dictionary<string, object?>
        {
            ["ok"] = true, ["from"] = from, ["to"] = game.Tick, ["tick"] = game.Tick, ["finished"] = game.Finished,
            ["entities"] = game.World.Entities.Count, ["hash"] = hash,
            ["os"] = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsLinux() ? "Linux" :
                OperatingSystem.IsMacOS() ? "macOS" : Environment.OSVersion.Platform.ToString(),
            ["architecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["dotnet"] = Environment.Version.ToString(),
            ["engineCommit"] = commit is { Length: 40 } && commit.All(Uri.IsHexDigit) ? commit : "unknown",
            ["optimized"] = optimized, ["sampleEvery"] = Interval, ["step"] = steps.Summary()
        };
        // Only include trusted field names in a successful measurement. Replay versions are free text.
        var warnings = diagnostics.WarningFields.Select(field => $"Replay {field} differs from the current game.").ToList();
        if (!optimized) warnings.Add("Debug build detected. Use Release for CPU comparisons.");
        if (warnings.Count > 0) result["warnings"] = warnings;
        if (canSave) result["snapshot"] = snapshots.Summary();
        else result["snapshotReason"] = "Game state could not be saved. Check type registration and format 1 compatibility.";
        if (draw != null) result["draw"] = draws.Summary();
        return result;
    }
}
