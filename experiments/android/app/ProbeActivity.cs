using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using Engine.Gpu;
using Org.Libsdl.App;
using Wickwharf;
using static SDL3.SDL;
using Build = Android.OS.Build;
using Color = Android.Graphics.Color;
using Debug = Android.OS.Debug;

namespace EngineProbe;

[Activity(Name = "dev.engine.probe.ProbeActivity", MainLauncher = true, Exported = true,
    Theme = "@android:style/Theme.Material.NoActionBar.Fullscreen",
    LaunchMode = LaunchMode.SingleTask, ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize |
        ConfigChanges.ScreenLayout | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode |
        ConfigChanges.SmallestScreenSize | ConfigChanges.Density | ConfigChanges.Keyboard |
        ConfigChanges.Navigation)]
public sealed class ProbeActivity : SDLActivity
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    readonly Stopwatch boot = Stopwatch.StartNew();
    readonly object gate = new();
    Games games = null!;
    TextView? card;
    bool active, ready, returning, hasGpu, images, audio, tapped;
    int returns, width, height;
    string device = "미지원", vulkan = "미확인", memory = "", timing = "";
    float hz;

    protected override string[] GetLibraries() => ["SDL3", "SDL3_ttf"];

    internal static void Report(object message) =>
        Android.Util.Log.Info("EngineProbe", JsonSerializer.Serialize(message, Json));

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
    }

    public override bool DispatchTouchEvent(MotionEvent? ev)
    {
        if (ev != null && ev.ActionMasked is MotionEventActions.Down or MotionEventActions.Up)
            Report(new { @event = "androidTouch", kind = ev.ActionMasked.ToString() });
        return base.DispatchTouchEvent(ev);
    }

    protected override void OnPause()
    {
        lock (gate)
        {
            active = false;
            if (ready) Checkpoint("pause");
        }
        base.OnPause();
    }

    protected override void OnResume()
    {
        base.OnResume();
        lock (gate)
        {
            if (ready && !active)
            {
                Checkpoint("resume");
                returning = true;
            }
            active = true;
        }
    }

    void Checkpoint(string name) =>
        Report(new { @event = name, tick = games.Tick, hash = games.Hash, gpu = hasGpu });

    string Extract()
    {
        var timer = Stopwatch.StartNew();
        using var reader = new StreamReader(Assets!.Open("revision.txt"));
        var info = PackageManager!.GetPackageInfo(PackageName!, PackageInfoFlags.Activities)!;
        string revision = $"{info.VersionCode}-{info.VersionName}-{reader.ReadToEnd()}";
        string root = Path.Combine(FilesDir!.AbsolutePath, "probe");
        string marker = Path.Combine(root, "revision");
        bool copied = !File.Exists(marker) || File.ReadAllText(marker) != revision;
        if (copied)
        {
            string staging = root + ".extracting";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            using var zip = Assets.Open("probe.zip");
            ZipFile.ExtractToDirectory(zip, staging);
            File.WriteAllText(Path.Combine(staging, "revision"), revision);
            if (Directory.Exists(root)) Directory.Delete(root, true);
            Directory.Move(staging, root);
        }
        double extractMs = timer.Elapsed.TotalMilliseconds;
        long bytes = Directory.EnumerateFiles(Path.Combine(root, "data"), "*", SearchOption.AllDirectories)
            .Sum(path => new FileInfo(path).Length);
        var resources = new Debug.MemoryInfo();
        Debug.GetMemoryInfo(resources);
        long startMs = boot.ElapsedMilliseconds;
        memory = $"{startMs} ms · {resources.TotalPss/1024} MB";
        Report(new { @event = "start", copied, bytes, extractMs, startMs, memory = resources.TotalPss, unit = "KiB PSS" });
        return root;
    }

    protected override void Main()
    {
        try
        {
            string root = Extract();
            games = new Games(root);
            games.ReplayBoth(false, Report);
            SetMainReady();
            if (!Init(InitFlags.Video)) throw new InvalidOperationException(GetError());
            nint window = CreateWindow("Engine Probe", 1280, 720, WindowFlags.Fullscreen | WindowFlags.HighPixelDensity);
            if (window == 0) throw new InvalidOperationException(GetError());
            try { Run(window, root); }
            finally { DestroyWindow(window); Quit(); }
        }
        catch (Exception e)
        {
            Report(new { @event = "error", type = e.GetType().Name, error = e.GetBaseException().Message });
            Show($"엔진 시험 실패\n{Build.Model}  Android {Build.VERSION.Release}\n{e.GetBaseException().Message}", false);
            while (!IsFinishing && !IsDestroyed) Thread.Sleep(150);
        }
    }

    void Run(nint window, string root)
    {
        GetWindowSizeInPixels(window, out width, out height);
        hz = WindowManager?.DefaultDisplay?.RefreshRate ?? 0;
        if (OperatingSystem.IsAndroidVersionAtLeast(24))
        {
            int version = PackageManager!.GetSystemAvailableFeatures()?
                .FirstOrDefault(feature => feature.Name == "android.hardware.vulkan.version")?.Version ?? 0;
            if (version != 0) vulkan = $"{version >> 22}.{(version >> 12) & 1023}.{version & 4095}";
        }
        using var sound = new SdlAudio(new Dictionary<string,string>
            { ["pickup"] = Path.Combine(root, "data/relay/pickup.wav") }, _ => { });
        audio = sound.Connected;
        sound.Play("pickup");
        Report(new { @event = "audio", open = audio, error = audio ? null : GetError() });

        using var gpu = TryDevice();
        hasGpu = gpu != null;
        if (gpu != null) device = gpu.DeviceName;
        Report(new { @event = "device", model = Build.Model, android = Build.VERSION.Release, width, height, hz,
            vulkan, backend = gpu?.Backend, device, driver = gpu?.DriverVersion });
        if (gpu != null)
        {
            images = games.Images(gpu, false, Report);
            gpu.Attach(window, true);
        }
        Loop(window, gpu);
    }

    static FrameDevice? TryDevice()
    {
        try { return new FrameDevice(); }
        catch (InvalidOperationException e) when (e.InnerException is DeviceFailure)
        {
            Report(new { @event = "unavailable", error = e.Message });
            return null;
        }
    }

    void Loop(nint window, FrameDevice? gpu)
    {
        var input = new ProbeInput(window);
        var watch = Stopwatch.StartNew();
        double previous = 0, interval = 0, cpu = 0, next = 0;
        int frames = 0;
        while (input.Pump())
        {
            if (input.Pressed && !tapped)
            {
                tapped = true;
                if (ready) Summary();
            }
            bool resume;
            lock (gate)
            {
                resume = returning;
                if (active && !resume && watch.Elapsed.TotalMilliseconds >= next)
                {
                    games.Advance();
                    next = watch.Elapsed.TotalMilliseconds + 1000.0 / Harbour.Hz;
                }
            }
            if (!Volatile.Read(ref active)) { Thread.Sleep(30); continue; }
            long started = SystemClock.CurrentThreadTimeMillis();
            if (gpu != null)
            {
                bool shown = gpu.Present(games.Draw(), resume, out var capture);
                if (!shown) { Thread.Sleep(15); continue; }
                if (resume)
                {
                    if (capture == null) throw new InvalidDataException("Missing resume frame");
                    var rgb = SceneRgb.Measure(capture.Rgba, capture.Width, capture.Height);
                    Report(new { @event = "rgb", tick = games.Tick, rgb });
                    if (!rgb.Pass) throw new InvalidDataException("Empty game image after resume");
                }
            }
            else Thread.Sleep(30);
            double now = watch.Elapsed.TotalMilliseconds;
            lock (gate)
            {
                if (!active) continue;
                if (resume && returning)
                {
                    returning = false;
                    returns++;
                    Checkpoint("present");
                    Summary();
                }
                if (ready) continue;
                if (frames > 0)
                {
                    interval += now - previous;
                    cpu += SystemClock.CurrentThreadTimeMillis() - started;
                }
                previous = now;
                if (++frames == 13)
                {
                    ready = true;
                    timing = hasGpu ? $"간격 {interval/12:F1} ms · CPU {cpu/12:F1} ms" : "그림은 휴대폰에서 확인";
                    var resources = new Debug.MemoryInfo();
                    Debug.GetMemoryInfo(resources);
                    Report(new { @event = "ready", gpu = hasGpu, frames = hasGpu ? frames : 0,
                        intervalMs = hasGpu ? interval/12 : (double?)null, cpuMs = hasGpu ? cpu/12 : (double?)null,
                        readyMs = boot.ElapsedMilliseconds, pssKiB = resources.TotalPss });
                    Summary();
                }
            }
        }
    }

    void Summary()
    {
        string verdict = !hasGpu ? "장치 미지원" : images ? "통과" : "실패";
        Show($"{Build.Model} · Android {Build.VERSION.Release} · {width}×{height} · {hz:F0} Hz\n" +
            $"Vulkan {vulkan} · {device}\n두 기록 통과  |  그림 {verdict}  |  소리 {(audio ? "열림" : "실패")}\n" +
            $"{memory}  |  {timing}\n" +
            $"터치 {(tapped ? "통과" : "가운데 누르기")}  |  홈 복귀 {returns}/3 {(returns >= 3 ? "완료" : "시험 중")}",
            images && audio);
    }

    void Show(string text, bool good) => RunOnUiThread(() =>
    {
        if (IsFinishing || IsDestroyed) return;
        if (card == null)
        {
            card = new TextView(this) { TextSize = 17, Gravity = GravityFlags.Center, Clickable = false };
            card.SetTextColor(Color.White);
            card.SetPadding(16, 12, 16, 12);
            card.LayoutChange += (_, _) =>
            {
                int[] point = new int[2];
                card.GetLocationOnScreen(point);
                Report(new { @event = "card", top = point[1], bottom = point[1]+card.Height });
            };
            AddContentView(card, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Center));
            card.Post(() =>
            {
                var view = Window!.DecorView;
                int[] origin = new int[2];
                view.GetLocationOnScreen(origin);
                Report(new { @event = "target", x = origin[0] + view.Width/2, y = origin[1] + view.Height/2,
                    width = view.Width, height = view.Height, focus = HasWindowFocus });
            });
        }
        card.SetBackgroundColor(good ? Color.Argb(220, 8, 61, 57) : Color.Argb(225, 89, 36, 34));
        card.Text = text;
    });
}
