using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;

namespace DesktopCheck;

internal static class Hardware
{
    public static bool IsSoftware(string? gpu) =>
        Regex.IsMatch(gpu ?? "", "software|llvmpipe|lavapipe|softpipe|swiftshader|warp|microsoft basic|device simulator",
            RegexOptions.IgnoreCase);

    public static bool Matches(string? cpu, string? gpu, string? resolution, string? drawable, double? hz) =>
        Regex.IsMatch(cpu ?? "", @"\bi7-10700\b", RegexOptions.IgnoreCase) &&
        Regex.IsMatch(gpu ?? "", @"\bRTX 3070\s*$", RegexOptions.IgnoreCase) &&
        drawable == "1920x1080" && hz is >= 239 and <= 241 &&
        resolution?.Split('x') is [var width, var height] &&
        int.TryParse(width, out int w) && w >= 1920 &&
        int.TryParse(height, out int h) && h >= 1080;
}

internal sealed record Stats(double Median, double P95, double P99, double Max)
{
    public static Stats? Of(List<double> samples)
    {
        if (samples.Count == 0) return null;
        samples.Sort();
        double Rank(double p) => samples[(int)Math.Ceiling(samples.Count * p) - 1];
        double median = (samples[(samples.Count - 1) / 2] + samples[samples.Count / 2]) / 2;
        return new(median, Rank(.95), Rank(.99), samples[^1]);
    }
}

internal abstract record Segment(string Scene, bool RequestedVsync)
{
    public bool? Vsync { get; set; }
    public bool Unsupported => Vsync.HasValue && Vsync != RequestedVsync;
    public string? Reason { get; set; }
    public bool Valid => Reason == null && !Unsupported;
    public string? RetryReason { get; private set; }
    public bool Retried => RetryReason != null;
    public int Frames { get; set; }
    public string? PassReason { get; protected set; }

    protected string? SkipReason(bool reference) =>
        Unsupported ? "Requested present mode unavailable" :
        Reason ?? (reference ? null : "Not a reference PC run");

    // Stop starting work 15 seconds before the three-minute limit. A ten-second
    // memory trial can use that allowance, leaving five seconds for cleanup.
    public static bool OutOfTime(long elapsedMs, int neededMs) =>
        elapsedMs >= 165_000 || elapsedMs + neededMs >= 175_000;

    public static T Collect<T>(Func<T> create, Action<T> sample, Func<bool> expired) where T : Segment
    {
        var run = create();
        if (expired())
        {
            run.Reason = "Not measured";
            return run;
        }
        sample(run);
        if (run.Valid || run.Unsupported || expired()) return run;
        var retry = create();
        retry.RetryReason = run.Reason;
        sample(retry);
        return retry;
    }
}

internal sealed record MemoryTrial(string Scene, int SecondMs = 1000) : Segment(Scene, false)
{
    readonly List<double> initial = [], final = [];
    readonly List<long> times = [];
    long lastMs;
    internal IReadOnlyList<long> WindowTimesMs => times;
    internal long MaxGapMs { get; private set; }
    public int DurationMs => 10 * SecondMs;
    public double? InitialBytes { get; private set; }
    public double? FinalBytes { get; private set; }
    public int InitialSamples => initial.Count;
    public int FinalSamples => final.Count;
    public bool? MemoryPass { get; private set; }

    internal static int WindowMs(bool quick) => quick ? 300 : 1000;

    internal void SampleWhile(Action<Stopwatch> render)
    {
        using var stop = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var timer = new Stopwatch();
        ExceptionDispatchInfo? failure = null;
        var sampler = new Thread(() =>
        {
            try
            {
                using var process = Process.GetCurrentProcess();
                int interval = SecondMs == WindowMs(true) ? 10 : 50;
                timer.Start();
                started.Set();
                while (timer.ElapsedMilliseconds < DurationMs)
                {
                    process.Refresh();
                    long bytes = process.WorkingSet64;
                    Record(timer.ElapsedMilliseconds, bytes);
                    if (stop.Wait(interval)) break;
                }
            }
            catch (Exception error)
            {
                failure = ExceptionDispatchInfo.Capture(error);
                started.Set();
            }
        }) { IsBackground = true, Name = "Working set sampler" };
        sampler.Start();
        try
        {
            started.Wait();
            if (timer.IsRunning) render(timer);
        }
        finally
        {
            stop.Set();
            sampler.Join();
        }
        failure?.Throw();
        Finish();
    }

    public void Record(long ms, long bytes)
    {
        if (ms < 0 || ms >= DurationMs) return;
        MaxGapMs = Math.Max(MaxGapMs, ms - lastMs);
        lastMs = ms;
        if (ms >= 2 * SecondMs && ms < 3 * SecondMs) initial.Add(bytes);
        else if (ms >= 9 * SecondMs) final.Add(bytes);
        else return;
        times.Add(ms);
    }

    public void Finish()
    {
        // Include late startup and the unsampled tail when diagnosing starvation.
        MaxGapMs = Math.Max(MaxGapMs, DurationMs - lastMs);
        InitialBytes = Stats.Of(initial)?.Median;
        FinalBytes = Stats.Of(final)?.Median;
        if (InitialSamples < 3 || FinalSamples < 3) Reason ??= "Insufficient working set samples";
    }

    public void Grade(bool reference)
    {
        PassReason = SkipReason(reference);
        if (InitialBytes == null || FinalBytes == null) PassReason ??= "No working set comparison";
        MemoryPass = PassReason == null ? FinalBytes * 10 <= InitialBytes * 11 : null;
    }
}

internal sealed record Cycle64Check(int ComparedPixels, int DifferentPixels, int MaxDifference)
{
    public bool Pass => MaxDifference <= 1;

    public static Cycle64Check Compare(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected)
    {
        if (actual.IsEmpty || actual.Length != expected.Length || actual.Length % 4 != 0)
            throw new ArgumentException("Expected two equally sized RGBA frames.");
        int different = 0, maximum = 0;
        for (int i = 0; i < actual.Length; i += 4)
        {
            int delta = 0;
            for (int c = i; c < i + 4; c++)
                delta = Math.Max(delta, Math.Abs(actual[c] - expected[c]));
            if (delta != 0) different++;
            maximum = Math.Max(maximum, delta);
        }
        return new(actual.Length / 4, different, maximum);
    }
}

internal sealed record Trial(string Scene, string Renderer, int Round, bool RequestedVsync)
    : Segment(Scene, RequestedVsync)
{
    public string? VsyncReason => Vsync == null ? Reason ?? "WinForms does not expose swapchain synchronization" : null;
    public Stats? IntervalMs { get; set; }
    public string? IntervalReason => IntervalMs == null ? "No presentation interval" : null;
    public Stats? CpuMs { get; set; }
    public string? CpuReason => CpuMs == null ? "Thread CPU clock unavailable or no samples" : null;
    public Stats? DrawCalls { get; set; }
    public string? DrawCallsReason => DrawCalls == null ? "Native draw count unavailable" : null;
    public double? GpuMs => null;
    public string GpuReason => "No GPU timestamps on this presentation path";
    public long? StartBytes { get; set; }
    public long? EndBytes { get; set; }
    public int? Missed { get; set; }
    public double? MissRatio => Frames > 0 ? (double?)Missed / Frames : null;
    public string? MissReason => MissRatio == null ? "Requires VSync, known refresh and completed frames" : null;
    public bool? Pass { get; set; }
    public bool? MemoryPass => null;
    public string MemoryReason => "See memoryTrials for continuous working set measurements";

    public void GradeScene3D(bool reference)
    {
        Pass = null;
        PassReason = SkipReason(reference) ?? (Scene != "shadow" ? "Comparison only" :
            Vsync != false || IntervalMs == null || CpuMs == null ? "Missing immediate presentation or CPU samples" : null);
        if (PassReason == null) Pass = IntervalMs!.P95 <= 16.7 && CpuMs!.P95 <= 16.7;
    }

    public void Grade(bool reference, Cycle64Check? cycle64 = null)
    {
        if (Valid && Scene == "cycle64" && cycle64 is { Pass: false })
        {
            Pass = false;
            PassReason = "Cycle64 pixels differ from the single-batch reference";
            return;
        }
        Pass = null;
        PassReason = SkipReason(reference) ?? (Renderer != "sdl" ? "Legacy cost only" :
            Scene is "alpha" or "gradient" ? "Overdraw cost only" : null);
        if (PassReason != null) return;
        bool game = Scene is "Relay" or "Sunpost" or "Skyway";
        if (Vsync == false && IntervalMs != null) Pass = IntervalMs.P99 <= (game ? 8.3 : 16.7);
        else if (Vsync == true && game && MissRatio.HasValue) Pass = MissRatio <= .01;
        else PassReason = "No VSync target for this scene";
    }
}
