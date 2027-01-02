using System.Diagnostics;
using System.Numerics;
using Engine.Core;
using Engine.Gpu;
using Engine.TwoD;
using Skyway;
using StbImageSharp;

namespace DesktopCheck;

internal sealed partial class Measure
{
    public void RunScene3D()
    {
        total.Start();
        var check = result.Scene3D = new Scene3DResult();
        try
        {
            // Do not wait indefinitely for a console response in the timed mode.
            var display = new Display(result, null, false);
            string? reason = SwitchTo(display);
            if (reason != null) reason = SwitchTo(display = new Display(result, null, false));
            if (reason != null)
            {
                result.PreflightSkippedReason = reason;
                return;
            }
            Console.WriteLine($"{result.Cpu}   {result.Gpu}   {result.Resolution}   {result.RefreshHz} Hz");
            Console.WriteLine("재질과 그림자를 기준 그림과 비교합니다.");
            var swatches = SceneModels.Read(true, out _);
            check.Swatches = SceneChecks.Alternating(display.Device, swatches[0], swatches[1], true)(false);
            if (Expired()) return;
            // A FrameDevice supports one registered scene. Verify the second device
            // has selected the same driver and adapter as the measurement window.
            using (var device = new FrameDevice())
            {
                if (device.Backend != result.Driver || device.DeviceName != display.Device.DeviceName)
                {
                    result.PreflightSkippedReason = "Display or adapter changed";
                    return;
                }
                using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "data", "shadow.png"));
                var reference = ImageResult.FromStream(file, ColorComponents.RedGreenBlueAlpha);
                check.Shadow = ScenePixels.CompareShadow(SceneChecks.Shadow(device), reference.Data);
            }
            result.Save();
            if (Expired()) return;

            using var process = Process.GetCurrentProcess();
            if (result.Quick)
            {
                var probe = new Trial("single", "sdl", 1, true);
                Sample(probe, process, cover: true);
                result.CoverageProbe = probe;
            }
            if (Expired()) return;
            var load = new LoadScene(check, result.Quick);
            for (int round = 1; round <= 2; round++)
            {
                string[] order = ["shadow", "plain", "paced", "Skyway"];
                Random.Shared.Shuffle(order);
                foreach (string name in order)
                {
                    var run = Segment.Collect(() => new Trial(name, "sdl", round, name == "paced"),
                        t => Sample3D(t, process, load, check), () => Expired());
                    result.Trials.Add(run);
                    result.Save();
                }
            }
            if (!Expired()) check.Cpu = MeasureCpu();
        }
        finally
        {
            current?.Dispose();
            current = null;
            check.ElapsedMs = total.Elapsed.TotalMilliseconds;
            check.Grade(result.Trials, result.Reference, result.Software, Expired());
        }
    }

    void Sample3D(Trial trial, Process process, LoadScene load, Scene3DResult check)
    {
        Console.WriteLine($"{trial.Round}/2 {trial.Scene}  수직 동기 요청 {(trial.RequestedVsync ? "켬" : "끔")}");
        load.Shadows = trial.Scene != "plain";
        IDesktopScene scene = trial.Scene == "Skyway" ? new Scene("Skyway", shadows: true) : load;
        scene.Reset();
        scene.Next();
        var display = new Display(result, scene, trial.RequestedVsync);
        trial.Vsync = display.Vsync;
        trial.Reason = SwitchTo(display);
        if (trial.Reason != null) return;
        if (Expired())
        {
            trial.Reason = "Not measured";
            return;
        }
        // Each trial owns a fresh swapchain and device. Finish the upload
        // frame before queuing any warm-up or measured frames on that device.
        if (scene == load)
        {
            long start = Stopwatch.GetTimestamp();
            if (!display.CaptureFirst())
            {
                trial.Reason = "Presentation unavailable";
                return;
            }
            check.FirstDrawMs ??= Stopwatch.GetElapsedTime(start).TotalMilliseconds - check.UploadMs;
            var counts = check.Load!;
            var device = display.Device;
            if (device.ModelVertexUploads != counts.Models || device.ModelIndexUploads != counts.Models ||
                device.ModelTextureUploads != counts.Materials + 4 * counts.FiveMaps ||
                device.ModelSamplerBinds != counts.Objects)
                throw new InvalidDataException("Unexpected 3D model uploads or material switches.");
            check.VerifiedLoads++;
            if (result.Quick) Console.WriteLine($"Verified 3D uploads {check.VerifiedLoads}, draws {display.Calls}");
            trial.Reason = display.Check();
            if (trial.Reason != null) return;
        }
        TimeTrial(trial, process, display, scene);
    }

    CpuChecks? MeasureCpu()
    {
        var timer = Stopwatch.StartNew();
        bool Stop() => timer.ElapsedMilliseconds >= 4800 || Expired();
        const int bodies = 6000;
        var world = new World();
        var space = CollisionSpace2D.Create(world, new CollisionLayer2D("wall", [], []));
        for (int i = 0; i < bodies; i++)
        {
            if (Stop()) return null;
            world.Spawn($"wall{i}").Add(new CollisionBody2D(new(i%100*80, i/100*80), "wall", new(20,20)));
        }
        Vector2 origin = new(-40, -40), near = new(80, 80), far = new(8000, 4800);
        space.Raycast(origin, near);
        space.Raycast(origin, far);
        List<double> shortRays = [], longRays = [], ticks = [];
        for (int i = 0; i < 256 && timer.ElapsedMilliseconds < 1800 && !Stop(); i++)
        {
            long start = Stopwatch.GetTimestamp();
            space.Raycast(origin, near);
            shortRays.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
            start = Stopwatch.GetTimestamp();
            space.Raycast(origin, far);
            longRays.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        }
        if (Stop()) return null;
        var game = SkyGame.Load("samples/Skyway/data/level.json");
        foreach (var input in Replay<Drive>.Read("samples/Skyway/data/win.json").Inputs)
        for (int i = 0; i < input.Ticks; i++)
        {
            if (Stop()) return null;
            long start = Stopwatch.GetTimestamp();
            game.Step(input.Input);
            ticks.Add(Stopwatch.GetElapsedTime(start).TotalMicroseconds);
        }
        if (shortRays.Count == 0 || ticks.Count == 0 || Stop()) return null;
        return new(bodies, Stats.Of(shortRays)!, Stats.Of(longRays)!, Stats.Of(ticks)!,
            game.Status == Flight.Won, timer.Elapsed.TotalMilliseconds);
    }
}
