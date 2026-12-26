using System.Diagnostics;
using System.Runtime.InteropServices;
using Engine.Gpu;
using static SDL3.SDL;

namespace DesktopCheck;

internal static class Measure
{
    [DllImport("kernel32.dll")] static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")] static extern bool GetThreadTimes(nint thread, out long start,
        out long end, out long kernel, out long user);
    [DllImport("libc")] static extern int clock_gettime(int clock, out TimeSpec value);
    [StructLayout(LayoutKind.Sequential)]
    struct TimeSpec { public long Seconds, Nanoseconds; }

    static double? CpuTime()
    {
        if (OperatingSystem.IsWindows())
            return GetThreadTimes(GetCurrentThread(), out _, out _, out long kernel, out long user)
                ? (kernel + user) / 10000.0 : null;
        const int ThreadCpuTime = 3;
        return clock_gettime(ThreadCpuTime, out var time) == 0
            ? time.Seconds * 1000 + time.Nanoseconds / 1e6 : null;
    }

    public static void Run(Results result)
    {
        var total = Stopwatch.StartNew();
        using var process = Process.GetCurrentProcess();
        if (result.Quick)
        {
            var probe = new Trial("single", "sdl", 1, true);
            Sample(probe, result, process, cover: true);
            probe.Grade(false, null);
            result.CoverageProbe = probe;
        }
        for (int round = 1; round <= 2; round++)
        {
            var order = new List<Trial>();
            foreach (bool sync in new[] { true, false })
            {
                foreach (string name in Scene.All) order.Add(new(name, "sdl", round, sync));
#if WINDOWS
                foreach (string name in Scene.Games) order.Add(new(name, "winForms", round, sync));
#endif
            }
            Random.Shared.Shuffle(CollectionsMarshal.AsSpan(order));
            foreach (Trial trial in order)
            {
                if (total.Elapsed.TotalSeconds >= 165) throw new TimeoutException();
                Console.WriteLine($"{round}/2 {trial.Scene} {trial.Renderer}  VSync 요청 {(trial.RequestedVsync ? "켬" : "끔")}");
                Sample(trial, result, process);
                trial.Grade(result.Reference, result.Trials.Find(t => t.Scene == trial.Scene &&
                    t.Renderer == trial.Renderer && t.RequestedVsync == trial.RequestedVsync));
                result.Trials.Add(trial);
                result.Save();
            }
        }
    }

    static void Sample(Trial trial, Results result, Process process, bool cover = false)
    {
        var scene = new Scene(trial.Scene);
        scene.Reset();
        scene.Next();
        using IDisplay display =
#if WINDOWS
            trial.Renderer == "winForms" ? new Legacy(trial.Scene, scene, result.Quick) :
#endif
            new Display(result, scene, trial.RequestedVsync);
        trial.Vsync = display.Vsync;
        if (trial.Vsync != null && trial.Vsync != trial.RequestedVsync) trial.Reason = "Requested present mode unavailable";
        var timer = Stopwatch.StartNew();
        do
        {
            display.Check();
            if (display.Present() && result.Quick) break;
            scene.Next();
        } while (timer.ElapsedMilliseconds < (result.Quick ? 500 : 300));

        if (cover) ((Display)display).Cover();
        scene.Reset();
        var intervals = new List<double>(2048);
        var cpu = new List<double>(2048);
        var calls = new List<double>(2048);
        process.Refresh();
        trial.StartBytes = process.WorkingSet64;
        timer.Restart();
        bool paced = trial.RequestedVsync && display.Vsync != false;
        long last = 0;
        do
        {
            long start = Stopwatch.GetTimestamp();
            double? begin = CpuTime();
            string? invalid = display.Check();
            if (invalid != null) trial.Reason = invalid;
            scene.Next();
            if (!display.Present())
            {
                trial.Reason ??= "Presentation unavailable";
                break;
            }
            long now = Stopwatch.GetTimestamp();
            double? work = CpuTime() - begin;
            if (last != 0)
            {
                intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                if (work.HasValue) cpu.Add(work.Value);
                if (display.Calls is int count) calls.Add(count);
            }
            last = now;
            if (paced)
            {
                double rest = SdlWindow.Rest(result.RefreshHz ?? 0, Stopwatch.GetElapsedTime(start).TotalSeconds);
                if (rest > 0) DelayPrecise((ulong)(rest * 1e9));
            }
        } while (result.Quick ? intervals.Count < 3 : intervals.Count == 0 || timer.Elapsed.TotalSeconds < 2);

        process.Refresh();
        trial.EndBytes = process.WorkingSet64;
        trial.Frames = intervals.Count;
        if (trial.Frames == 0) trial.Reason ??= "No presentation interval";
        if (display.Check() is string reason) trial.Reason = reason;
        trial.IntervalMs = Stats.Of(intervals);
        trial.CpuMs = cpu.Count == trial.Frames ? Stats.Of(cpu) : null;
        trial.DrawCalls = Stats.Of(calls);
        if (display.Vsync == true && result.RefreshHz is double hz && trial.Frames > 0)
            trial.Missed = intervals.Count(ms => ms > 1500 / hz);
    }
}
