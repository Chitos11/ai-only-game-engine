using System.Diagnostics;
using DateTime = System.DateTime;
using Engine.Cli;
using Engine.Controls;
using Engine.Core;
using Engine.Gpu;
using Starter;
using static SDL3.SDL;

internal static partial class WindowProbe
{
    static readonly string Level = "templates/starter/data/level.json";

    public static void Lifecycle()
    {
        ActivityTiming();
        ScriptedLifecycle();
        EditedWindow(false);
        EditedWindow(true);
        foreach (var mode in new[] { "focus", "minimize", "both", "close" }) RealPause(mode);
        Console.WriteLine("SDL lifecycle passed");
    }

    static void ActivityTiming()
    {
        var samples = new List<(TimeSpan, ResumeReason)>();
        var activity = new WindowActivity(60, (time, why) => samples.Add((time, why)));
        void Frame(int ms, bool active = true) => activity.Frame(DateTime.UnixEpoch.AddMilliseconds(ms), active);
        Frame(0);
        Frame(4900);
        activity.Dispatch();
        Require(samples.Count == 0, "4.9 second frame");
        Frame(9900);
        activity.Dispatch();
        activity.Dispatch();
        Frame(10100, false);
        Frame(11400, false);
        Frame(14000);
        Frame(14100);
        activity.Dispatch();
        Frame(15000, false);
        Frame(1000);
        activity.Dispatch();
        Frame(500);
        activity.Dispatch();
        Require(samples.SequenceEqual([
            (TimeSpan.FromMilliseconds(4750), ResumeReason.Stalled),
            (TimeSpan.FromMilliseconds(3900), ResumeReason.Inactive),
            (TimeSpan.Zero, ResumeReason.Inactive)]), "elapsed UTC, backwards clock or duplicate notification");
        AllocationCheck.Zero(() =>
        {
            var timer = new WindowActivity(60, (_, _) => { });
            void Run()
            {
                for (int i = 0; i < 1000; i++)
                {
                    timer.Frame(DateTime.UnixEpoch.AddSeconds(i), i % 7 != 0);
                    timer.Dispatch();
                }
            }
            Run();
            long before = GC.GetAllocatedBytesForCurrentThread();
            Run();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }, Console.WriteLine, "resume polling");
    }

    static SdlWindow<Demo, Input> Open(Demo game, PlaySession<Demo, Input> session)
    {
        var controls = new InputProfile<Input>("templates/starter/data/input.json",
            ["right", "restart", "close"], [], state => new(state.Down("right")));
        return new(game, "Lifecycle", DemoFrame.Size, controls, (_, _, _) => session,
            null, null, false, Console.WriteLine, null);
    }

    static void ScriptedLifecycle()
    {
        foreach (string mode in new[] { "end", "close", "inactive", "throw", "expect", "twice" })
        {
            var game = new Demo(File.ReadAllText(Level));
            var calls = new List<string>();
            var session = new PlaySession<Demo, Input>(() => game, (_, value) =>
            {
                calls.Add("step");
                if (mode == "throw") throw new InvalidOperationException("step failed");
                game.Step(value);
            }, () => { }, DemoFrame.Draw)
            {
                Resumed = (time, why) =>
                {
                    Require(why == ResumeReason.Inactive && time == TimeSpan.FromSeconds(2), "drive elapsed");
                    calls.Add("resume");
                },
                Suspending = () => calls.Add("suspend"),
                Closed = () => calls.Add("closed")
            };
            using var window = Open(game, session);
            window.UtcNow = () => throw new Exception("script read UTC");
            DriveStep end = mode switch
            {
                "inactive" => new(42, Focus: false),
                "close" => new(1, Down: ["Escape"]),
                "expect" => new(1, Expect: new() { ["x"] = 100 }),
                _ => new(1)
            };
            DriveStep[] repeat = mode == "twice" ? [
                new(17, Focus: false), new(100, Minimized: true),
                new(3, Focus: true), new(0, Minimized: false), new(1)
            ] : [];
            ((IDrivenWindow<Demo>)window).Drive(new(1, [
                new(1), new(17, Focus: false), new(100, Minimized: true),
                new(3, Focus: true, Minimized: true), new(0, Minimized: false), end, .. repeat
            ]), g => GameJson.ToElement(g.Snapshot(null)));
            try
            {
                window.Play(null);
                Require(mode is not ("throw" or "expect"), "lost failure");
            }
            catch (InvalidOperationException ex) when (mode == "throw" && ex.Message == "step failed") { }
            catch (InvalidDataException ex) when (mode == "expect" && ex.Message.Contains("state.x")) { }
            string expected = mode switch
            {
                "twice" => "step suspend resume step suspend resume step closed",
                "throw" => "step",
                "expect" => "step suspend resume step",
                "inactive" or "close" => "step suspend closed",
                _ => "step suspend resume step closed"
            };
            Require(string.Join(" ", calls) == expected, $"drive {mode}: {string.Join(" ", calls)}");
        }
    }

    static void PostWindow(EventType type)
    {
        var ev = new Event { Type = (uint)type };
        Require(PushEvent(ref ev), "post " + type);
    }

    static void EditedWindow(bool hidden)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string scene = Path.Combine(dir.FullName, "level.json");
            string json = File.ReadAllText(Level);
            File.WriteAllText(scene, json);
            var watcher = new SceneWatch<Demo, Input>(scene, 0, (text, _) => new(text), Console.Error, out var game);
            for (int i = 0; i < 2048; ++i) { watcher.Recording.Append(default); game.Step(default); }
            int callbacks = 0, slices = 0, stepsAfter = 0;
            bool changed = false, started = false;
            DateTime utc = DateTime.UnixEpoch;
            using var window = Open(game, new(() => game, (_, value) =>
            {
                if (changed)
                {
                    Require(callbacks == (hidden ? 1 : 0), "notification before first live step");
                    stepsAfter++;
                }
                watcher.Recording.Append(value);
                game.Step(value);
            }, () => { }, DemoFrame.Draw)
            {
                Replace = (next, _) => { game = next; changed = true; utc = utc.AddSeconds(7); },
                Resumed = (duration, reason) =>
                {
                    Require(reason == ResumeReason.Inactive && duration >= TimeSpan.FromSeconds(7), "edit stall");
                    callbacks++;
                }
            });
            window.Watch(watcher);
            window.UtcNow = () => utc;
            var timeout = Stopwatch.StartNew();
            window.NextFrame = () =>
            {
                Require(timeout.Elapsed.TotalSeconds < 45, "scene reload timeout");
                if (!started)
                {
                    started = true;
                    if (hidden) PostWindow(EventType.WindowFocusLost);
                    File.WriteAllText(scene, json.Replace("\"goal\": 120", "\"goal\": 83"));
                }
                if (watcher.Replaying) { slices++; utc = utc.AddSeconds(6); }
                if (changed && hidden && stepsAfter == 0) PostWindow(EventType.WindowFocusGained);
                if (stepsAfter >= 2) PostWindow(EventType.WindowCloseRequested);
                return TimeSpan.FromMilliseconds(17);
            };
            window.Play(watcher.Recording);
            Require(game.Goal == 83 && slices >= 8 && stepsAfter >= 2, "long edit replay");
        }
        finally { dir.Delete(true); }
    }

    // Use the actual desktop and event pump. Time the period after the OS
    // confirms the transition, independently of the player's UTC clock.
    static void RealPause(string mode)
    {
        var game = new Demo(File.ReadAllText(Level));
        var timeout = Stopwatch.StartNew();
        var away = new Stopwatch();
        int stage = 0, closes = 0, resumes = 0;
        long tick = -1;
        bool beforeStep = false, requested = false;
        int suspensions = 0;
        nint cover = 0;
        using var window = Open(game, new(() => game, (_, input) =>
        {
            if (stage == 2)
            {
                Require(beforeStep && tick == game.Tick, mode + " missed first step");
                stage = 3;
            }
            Require(stage != 1 || !away.IsRunning, mode + " stepped while inactive");
            game.Step(input);
        }, () => { }, DemoFrame.Draw)
        {
            Resumed = (time, reason) =>
            {
                if (stage == 0) return; // Initial window activation.
                Require(stage == 2 && ++resumes == 1 && reason == ResumeReason.Inactive &&
                    Math.Abs((time - away.Elapsed).TotalSeconds) <= 1, $"{mode}: {time} vs {away.Elapsed}");
                beforeStep = true;
                Console.WriteLine($"{mode} elapsed {away.Elapsed.TotalSeconds:F2}, reported {time.TotalSeconds:F2}");
            },
            Suspending = () => suspensions++,
            Closed = () => closes++
        });
        var host = window.Surface.Handle;
        window.NextFrame = () =>
        {
            Require(timeout.Elapsed.TotalSeconds < 30, mode + " window timeout");
            if (stage == 0 && game.Tick > 0 && GetKeyboardFocus() == host)
            {
                stage = 1;
                if (mode != "minimize")
                {
                    cover = CreateWindow("Other", 200, 100, WindowFlags.AlwaysOnTop);
                    Require(cover != 0 && RaiseWindow(cover) && SyncWindow(cover), "open cover");
                }
                if (mode == "minimize")
                    Require(MinimizeWindow(host), "minimize");
            }
            else if (stage == 1)
            {
                var minimized = (GetWindowFlags(host) & WindowFlags.Minimized) != 0;
                if (!away.IsRunning)
                {
                    if (mode == "minimize" ? minimized : GetKeyboardFocus() == cover)
                    {
                        tick = game.Tick;
                        away.Start();
                    }
                }
                else if (mode == "both" && !requested && away.Elapsed.TotalSeconds > 1)
                {
                    Require(MinimizeWindow(host), "minimize while covered");
                    requested = true;
                }
                else if (away.Elapsed.TotalSeconds >= 3.2)
                {
                    if (mode == "both") Require(requested && minimized, "did not minimize while covered");
                    away.Stop();
                    if (mode == "close") PostWindow(EventType.WindowCloseRequested);
                    else
                    {
                        stage = 2;
                        if (minimized) Require(RestoreWindow(host), "restore");
                        if (cover != 0) { DestroyWindow(cover); cover = 0; }
                        Require(RaiseWindow(host) && SyncWindow(host), "return focus");
                    }
                }
            }
            else if (stage == 3) PostWindow(EventType.WindowCloseRequested);
            return TimeSpan.FromMilliseconds(17);
        };
        try
        {
            window.Play(null);
            Require(suspensions == (mode is "minimize" or "both" ? 1 : 0), mode + " suspension count");
            Require(closes == 1 && (mode == "close" ? stage == 1 && resumes == 0 : stage == 3 && resumes == 1),
                mode + " closure");
        }
        finally { if (cover != 0) DestroyWindow(cover); }
    }
}
