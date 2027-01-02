using Engine.Gpu;
using static SDL3.SDL;

namespace Wickwharf;

internal static class ProbeTests
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidDataException($"Failed probe check: {name}");
    }

    public static void Verify()
    {
        uint properties = CreateProperties();
        Check(properties != 0, "SDL properties");
        try
        {
            FrameDevice.DisableUnusedFeatures(properties);
            foreach (string name in new[] { "clip_distance", "depth_clamping", "indirect_draw_first_instance",
                                             "anisotropy", "vertex_stage_storage_write" })
                Check(!GetBooleanProperty(properties, "SDL.gpu.device.create.feature." + name, true), name);
        }
        finally { DestroyProperties(properties); }

        var meter = new FrameMeter();
        Check(!meter.Frame(0, 99) && !meter.Frame(1999, 99) && !meter.Frame(2000, 99), "warmup");
        for (int i = 1; i <= 600; i++)
            Check(meter.Frame(2000 + 10*i, 3) == (i == 600), "frame limit");
        Check(meter.Result() == new Timing(600, 10, 10, 3), "600 intervals");

        meter.Reset();
        meter.Frame(0, 0);
        meter.Frame(2000, 0);
        meter.Frame(2090, 90);
        meter.Reset(); // A trip home must discard both the samples and the warmup.
        Check(!meter.Frame(40000, 1000) && !meter.Frame(42000, 1000), "restart");
        double now = 42000;
        for (int i = 1; i <= 20; i++)
            Check(!meter.Frame(now += i, i), "irregular sample");
        Check(meter.Frame(52001, 99), "ten seconds");
        Check(meter.Result() == new Timing(20, 10.5, 19, 10.5), "median, p95 and mean CPU");

        var errors = new ProbeDetails { AudioError = "test-audio", DeviceError = "test-vulkan" };
        Check(errors.Failures.Contains("test-audio") && errors.Failures.Contains("test-vulkan"), "raw errors");
        errors.DeviceError = null;
        errors.Image("relay", .5, .001, true);
        errors.Image("wick", 2, .077, false);
        Check(errors.Failures.Contains("RELAY") && errors.Failures.Contains("Wickwharf") &&
              errors.Failures.Contains("7.70%"), "both image metrics");
        Console.WriteLine("Probe properties, warmup, reset, frame statistics and failure messages passed");
    }
}
