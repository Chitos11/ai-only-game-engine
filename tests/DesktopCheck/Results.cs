using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Engine.Gpu;
#if WINDOWS
using Vortice.DXGI;
#endif

namespace DesktopCheck;

internal sealed record Response(string Game, string Item, string Answer, string? Note);

internal sealed class Results(bool quick, bool answersOnly)
{
    public bool Quick => quick;
    public bool AnswersOnly => answersOnly;
    public bool Completed { get; set; }
    public string? Cpu { get; } = Processor();
    public string? CpuReason => Cpu == null ? "No processor model available" : null;
    public string Os => RuntimeInformation.OSDescription;
    public string? EngineCommit { get; } = typeof(FrameDevice).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')
        .LastOrDefault(v => Regex.IsMatch(v, "^[a-f0-9]{40}$"));
    public string? CommitReason => EngineCommit == null ? "Built without Git revision" : null;
    public string? Gpu { get; set; }
    public string? GpuReason => Gpu == null ? "No adapter name from SDL" : null;
    public string? Driver { get; set; }
    public string? DriverVersion { get; set; }
    public string? DriverReason => DriverVersion == null ? "No driver version from SDL" : null;
    public string? Resolution { get; set; }
    public string? Drawable { get; set; }
    public bool GpuDebug { get; set; }
    public string? ResolutionReason => Resolution == null ? "No desktop mode" : null;
    public double? RefreshHz { get; set; }
    public string? RefreshReason => RefreshHz == null ? "No display refresh reported" : null;
    public string Target => Quick ? "320x180" : "1920x1080";
    bool softwareAdapter;
    public bool Software => softwareAdapter || Hardware.IsSoftware(Gpu);
    public bool Reference => !Quick && !Software && OperatingSystem.IsWindows() &&
        Hardware.Matches(Cpu, Gpu, Resolution, Drawable, RefreshHz);
    public string SdlScope => "Presentation intervals including replay, drawing, submission, driver waits and pacing. CPU is main thread on-CPU time. Working set in bytes.";
    public string? LegacyReason => OperatingSystem.IsWindows() ? null : "Windows only";
    public string LegacyScope => "GameWindow.Refresh including paint and double buffering. No observable scanout or forced VSync. Same requested pacing. Do not compare directly.";
    public List<Trial> Trials { get; } = [];
    public List<MemoryTrial> MemoryTrials { get; } = [];
    public List<PlayResult> Plays { get; } = [];
    public List<Response> Answers { get; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Scene3DResult? Scene3D { get; set; }
    public Trial? CoverageProbe { get; set; }
    public Cycle64Check? Cycle64Check { get; set; }
    public string? PreflightSkippedReason { get; set; }
    public bool TimedOut { get; set; }

    public void IdentifyAdapter(string name, string? version)
    {
        Gpu = name == "unknown" ? null : name;
        DriverVersion = string.IsNullOrWhiteSpace(version) ? null : version;
        softwareAdapter = false;
#if WINDOWS
        // D3D12 may omit a version. Look up only the adapter named by SDL, without recording IDs.
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint i = 0; factory.EnumAdapters1(i, out var adapter).Success; i++)
        {
            using (adapter)
            {
                var info = adapter.Description1;
                if (!string.Equals(info.Description.TrimEnd('\0'), Gpu, StringComparison.OrdinalIgnoreCase)) continue;
                softwareAdapter = info.Flags.HasFlag(AdapterFlags.Software);
                if (DriverVersion == null && adapter.CheckInterfaceSupport(typeof(IDXGIDevice).GUID, out long v).Success)
                    DriverVersion = $"{(ushort)(v >> 48)}.{(ushort)(v >> 32)}.{(ushort)(v >> 16)}.{(ushort)v}";
                break;
            }
        }
#endif
    }

    static string? Processor()
    {
        try
        {
            if (OperatingSystem.IsWindows())
                return (Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string)?.Trim();
            return File.ReadLines("/proc/cpuinfo").FirstOrDefault(x => x.StartsWith("model name"))?.Split(':').Last().Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return null; }
    }

    static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    readonly string file = $"desktop-check-{DateTime.UtcNow:yyyyMMdd-HHmmss-fffffff}Z.json";
    bool created;

    public void Save()
    {
        string temporary = file + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(stream, this, Options);
        File.Move(temporary, file, overwrite: created);
        created = true;
    }

    public static string ExitSummary(PlayResult play) =>
        $"{play.Game} {(play.Abnormal ? "비정상 종료" : "정상 종료")} (종료 코드 {play.ExitCode?.ToString() ?? "확인 불가"})";

    public void Summary()
    {
        Console.WriteLine($"\n요약  {file}");
        static string Grade(bool? value) => value switch { true => "통과", false => "실패", _ => "—" };
        if (Scene3D is { } scene)
        {
            foreach (var trial in Trials.Where(t => t.Scene == "shadow"))
                Console.WriteLine($"{trial.Round}회차  프레임 간격 p95 {trial.IntervalMs?.P95:F2} ms  CPU p95 {trial.CpuMs?.P95:F2} ms");
            Console.WriteLine($"3D {(scene.Pass == null ? "무효" : Grade(scene.Pass))}  {scene.Reason}");
            return;
        }
        if (Cycle64Check is { } check)
            Console.WriteLine($"cycle64 그림 {Grade(check.Pass)}  비교 {check.ComparedPixels}픽셀  " +
                $"다름 {check.DifferentPixels}픽셀  최대 채널 차이 {check.MaxDifference}");
        static string Mode(bool? value) => value switch { true => "켬", false => "끔", _ => "—" };
        static string Verdict(Segment t, bool? pass) =>
            (t.Unsupported ? "미지원" : t.Valid ? Grade(pass) : $"무효 ({t.Reason})") +
            (t.Retried ? " 재측정" : "");
        if (Trials.Count > 0) Console.WriteLine("장면          창        회차  VSync 요청  실제   프레임  p99(ms)  성능");
        foreach (Trial t in Trials)
            Console.WriteLine($"{t.Scene,-12} {t.Renderer,-9} {t.Round}        {Mode(t.RequestedVsync)}     {Mode(t.Vsync)}   " +
                $"{t.Frames,6}  {t.IntervalMs?.P99,7:F2}  {Verdict(t, t.Pass)}");
        foreach (var m in MemoryTrials)
            Console.WriteLine($"{m.Scene,-12} 메모리  VSync 요청 {Mode(m.RequestedVsync)} 실제 {Mode(m.Vsync)}  " +
                $"{m.InitialBytes / 1048576:F1} → {m.FinalBytes / 1048576:F1} MiB  {Verdict(m, m.MemoryPass)}");
        Segment[] all = [.. Trials, .. MemoryTrials];
        if (all.Length > 0)
            Console.WriteLine($"유효 {all.Count(t => t.Valid)}  무효 {all.Count(t => !t.Valid && !t.Unsupported)}  " +
                $"미지원 {all.Count(t => t.Unsupported)}  재측정 {all.Count(t => t.Retried)}");
        foreach (var play in Plays) Console.WriteLine(ExitSummary(play));
        foreach (var group in Answers.GroupBy(a => a.Game))
            Console.WriteLine($"{group.Key,-12} 정상 {group.Count(a => a.Answer == "y")}  이상 {group.Count(a => a.Answer == "n")}  건너뜀 {group.Count(a => a.Answer == "s")}");
    }
}
