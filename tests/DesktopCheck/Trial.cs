using System.Text.RegularExpressions;

namespace DesktopCheck;

internal static class Hardware
{
    public static bool IsSoftware(string? gpu) =>
        Regex.IsMatch(gpu ?? "", "software|llvmpipe|lavapipe|softpipe|swiftshader|warp|microsoft basic|device simulator",
            RegexOptions.IgnoreCase);

    public static bool Matches(string? cpu, string? gpu, string? resolution, double? hz) =>
        Regex.IsMatch(cpu ?? "", @"\bi7-10700\b", RegexOptions.IgnoreCase) &&
        Regex.IsMatch(gpu ?? "", @"\bRTX 3070\s*$", RegexOptions.IgnoreCase) &&
        resolution == "1920x1080" && hz is >= 239 and <= 241;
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

internal sealed record Trial(string Scene, string Renderer, int Round, bool RequestedVsync)
{
    public bool? Vsync { get; set; }
    public string? VsyncReason => Vsync == null ? "WinForms does not expose swapchain synchronization" : null;
    public string? Reason { get; set; }
    public bool Valid => Reason == null;
    public int Frames { get; set; }
    public Stats? IntervalMs { get; set; }
    public string? IntervalReason => IntervalMs == null ? "No presentation interval" : null;
    public Stats? CpuMs { get; set; }
    public string? CpuReason => CpuMs == null ? "Thread CPU clock unavailable or no samples" : null;
    public Stats? DrawCalls { get; set; }
    public string? DrawCallsReason => DrawCalls == null ? "Native draw count unavailable" : null;
    public double? GpuMs => null;
    public string GpuReason => "No GPU timestamps on this presentation path";
    public long StartBytes { get; set; }
    public long EndBytes { get; set; }
    public int? Missed { get; set; }
    public double? MissRatio => Frames > 0 ? (double?)Missed / Frames : null;
    public string? MissReason => MissRatio == null ? "Requires VSync, known refresh and completed frames" : null;
    public bool? Pass { get; set; }
    public bool? MemoryPass { get; set; }
    public string? PassReason { get; set; }
    public string? MemoryReason { get; set; }

    public void Grade(bool reference, Trial? previous)
    {
        Pass = MemoryPass = null;
        string? skip = !Valid ? Reason :
            !reference ? "Not a reference PC run" :
            Renderer != "sdl" ? "Legacy cost only" :
            Scene is "alpha" or "gradient" ? "Overdraw cost only" : null;
        PassReason = skip;
        MemoryReason = skip;
        if (skip != null) return;
        bool game = Scene is "Relay" or "Sunpost" or "Skyway";
        if (Vsync == false) Pass = IntervalMs!.P99 <= (game ? 8.3 : 16.7);
        else if (game && MissRatio.HasValue) Pass = MissRatio <= .01;
        else PassReason = "No VSync target for this scene";
        if (previous?.Valid == true) MemoryPass = EndBytes <= previous.EndBytes * 1.10;
        else MemoryReason = "Requires a valid first round";
    }
}
