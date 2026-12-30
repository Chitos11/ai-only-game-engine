using System.Diagnostics;
using System.Runtime.InteropServices;
using Engine.Gpu;
using static SDL3.SDL;

namespace DesktopCheck;

internal sealed class Measure(Results result) : IDisposable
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

    readonly Stopwatch total = new();
    IDisplay? current;

    public void Dispose() => current?.Dispose();

    // Show and activate the next window while our process still owns the foreground.
    // Release the old renderer before warming up or sampling the new one.
    string? SwitchTo(IDisplay next)
    {
        var previous = current;
        current = next;
        previous?.Dispose();
        var wait = Stopwatch.StartNew();
        while (next.Check() is string reason)
        {
            if (wait.ElapsedMilliseconds >= 750) return reason;
            Thread.Sleep(15);
        }
        return null;
    }

    public void Prepare(bool controlsOnly)
    {
        while (true)
        {
            string? problem = SwitchTo(new Display(result, null, false, controlsOnly));
            if (controlsOnly || result.Quick || problem == null) return;
            // Uncover the terminal so the user can read the prompt.
            current?.Dispose();
            current = null;
            Console.WriteLine(problem switch
            {
                "Window outside display" or "WindowDisplayChanged" =>
                    "측정 창이 화면을 벗어났습니다. 1920×1080 이상인 모니터를 기본 화면으로 설정하세요.",
                "Minimized, hidden or occluded" or "WindowMinimized" or "WindowHidden" or "WindowOccluded" =>
                    "창이 최소화되거나 가려졌습니다. 바탕 화면을 복원하고 위에 떠 있는 창을 닫으세요.",
                _ when problem.StartsWith("Drawable") =>
                    "창 크기가 맞지 않습니다. 해상도를 1920×1080 이상으로 설정하고 화면 배율을 확인하세요.",
                _ => "측정 창이 가려졌거나 초점이 없습니다. 다른 창을 치우고 이 터미널을 선택하세요."
            });
            Console.Write("Enter로 다시 확인하거나 s를 입력해 그대로 진행하세요. ");
            if (Console.ReadLine()?.Trim().ToLowerInvariant() is "s" or null)
            {
                result.PreflightSkippedReason = problem;
                return;
            }
        }
    }

    bool Expired(int neededMs = 0)
    {
        if (Segment.OutOfTime(total.ElapsedMilliseconds, neededMs)) result.TimedOut = true;
        return result.TimedOut;
    }

    public void Run()
    {
        total.Start();
        using var process = Process.GetCurrentProcess();
        if (result.Quick)
        {
            var probe = new Trial("single", "sdl", 1, true);
            Sample(probe, process, cover: true);
            probe.Grade(false);
            result.CoverageProbe = probe;
        }
        for (int round = 1; round <= 2; round++)
        {
            var order = new List<(string Scene, string Renderer, bool Sync)>();
            foreach (bool sync in new[] { true, false })
            {
                foreach (string name in Scene.All) order.Add((name, "sdl", sync));
#if WINDOWS
                foreach (string name in Scene.Games) order.Add((name, "winForms", sync));
#endif
            }
            Random.Shared.Shuffle(CollectionsMarshal.AsSpan(order));
            foreach (var (name, renderer, sync) in order)
            {
                var trial = Segment.Collect(() => new Trial(name, renderer, round, sync),
                    t => Sample(t, process), () => Expired());
                trial.Grade(result.Reference, result.Cycle64Check);
                result.Trials.Add(trial);
                result.Save();
            }
        }
        int second = result.Quick ? 100 : 1000;
        foreach (string name in new[] { "Skyway", "alternating" })
        {
            var memory = Segment.Collect(() => new MemoryTrial(name, second), SampleMemory,
                () => Expired(10 * second));
            memory.Grade(result.Reference);
            result.MemoryTrials.Add(memory);
            result.Save();
        }
        if (result.TimedOut) Console.WriteLine("시간 제한에 도달했습니다. 남은 구간은 미측정(Not measured)으로 저장했습니다.");
    }

    void SampleMemory(MemoryTrial trial)
    {
        Console.WriteLine($"{trial.Scene} 메모리  VSync 요청 끔");
        var scene = new Scene(trial.Scene);
        scene.Reset();
        var display = new Display(result, scene, false);
        trial.Vsync = display.Vsync;
        trial.Reason = SwitchTo(display);
        if (trial.Reason != null) return;
        if (Expired(trial.DurationMs))
        {
            trial.Reason = "Not measured";
            return;
        }

        // Slow submissions can take most of a second. Sample independently of frame boundaries.
        using var stop = new ManualResetEventSlim();
        var timer = Stopwatch.StartNew();
        var sampler = Task.Run(() =>
        {
            using var process = Process.GetCurrentProcess();
            while (timer.ElapsedMilliseconds < trial.DurationMs)
            {
                process.Refresh();
                long bytes = process.WorkingSet64;
                trial.Record(timer.ElapsedMilliseconds, bytes);
                if (stop.Wait(result.Quick ? 10 : 50)) break;
            }
        });
        try
        {
            while (timer.ElapsedMilliseconds < trial.DurationMs)
            {
                trial.Reason = display.Check();
                if (trial.Reason != null) break;
                scene.Next();
                if (!display.Present())
                {
                    trial.Reason = "Presentation unavailable";
                    break;
                }
                trial.Frames++;
            }
            trial.Reason ??= display.Check();
        }
        finally
        {
            stop.Set();
            sampler.GetAwaiter().GetResult();
        }
        trial.Finish();
        if (result.Quick || trial.InitialSamples < 3 || trial.FinalSamples < 3)
            Console.WriteLine($"Memory samples {trial.Scene} initial={trial.InitialSamples} final={trial.FinalSamples} " +
                $"maxGapMs={trial.MaxGapMs} timesMs=[{string.Join(",", trial.WindowTimesMs)}]");
    }

    void Sample(Trial trial, Process process, bool cover = false)
    {
        Console.WriteLine($"{trial.Round}/2 {trial.Scene} {trial.Renderer}  VSync 요청 {(trial.RequestedVsync ? "켬" : "끔")}");
        var scene = new Scene(trial.Scene);
        scene.Reset();
        scene.Next();
        IDisplay display =
#if WINDOWS
            trial.Renderer == "winForms" ? new Legacy(trial.Scene, scene, result.Quick) :
#endif
            new Display(result, scene, trial.RequestedVsync);
        trial.Vsync = display.Vsync;
        trial.Reason = SwitchTo(display);
        // The scene is still on tick zero. Read back once on the measured GPU
        // before warming up, outside every timed interval, even on software.
        if (trial.Scene == "cycle64" && display is Display sdl && result.Cycle64Check == null)
        {
            result.Cycle64Check = sdl.CheckCycle64();
            result.Save();
        }
        if (trial.Reason != null) return;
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
            if (Expired())
            {
                trial.Reason = "Time limit reached";
                break;
            }
            trial.Reason = display.Check();
            if (trial.Reason != null) break;
            scene.Next();
            if (!display.Present())
            {
                trial.Reason = "Presentation unavailable";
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
        trial.Reason ??= display.Check();
        if (trial.Frames == 0) trial.Reason ??= "No presentation interval";
        trial.IntervalMs = Stats.Of(intervals);
        trial.CpuMs = cpu.Count == trial.Frames ? Stats.Of(cpu) : null;
        trial.DrawCalls = Stats.Of(calls);
        if (display.Vsync == true && result.RefreshHz is double hz && trial.Frames > 0)
            trial.Missed = intervals.Count(ms => ms > 1500 / hz);
    }
}
