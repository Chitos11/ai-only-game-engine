using Point = System.Drawing.Point;
using System.Drawing;
using System.Runtime.InteropServices;
using Engine.Gpu;
using static SDL3.SDL;
#if WINDOWS
using Engine.Windows;
using Skyway;
using Sunpost;
#endif

namespace DesktopCheck;

internal interface IDisplay : IDisposable
{
    bool? Vsync { get; }
    int? Calls { get; }
    bool Present();
    string? Check();
}

internal sealed class Display : IDisplay
{
    readonly IDesktopScene? scene;
    readonly WindowSurface window;
    readonly Size size;
    nint cover;
    FrameDevice device = null!;
    string? invalid;
    public bool? Vsync => window.Vsync;
    public int? Calls => device.LastDrawCalls;

    public Display(Results result, IDesktopScene? scene, bool sync, bool controlsOnly = false)
    {
        this.scene = scene;
        size = result.Quick || controlsOnly ? new(320, 180) : new(1920, 1080);
        window = new WindowSurface("DesktopCheck", size, sync, Console.WriteLine, d =>
        {
            if (device != null) invalid = "Graphics device recreated";
            device = d;
            scene?.Register(d);
        });
        SetWindowBordered(window.Handle, false);
        SetWindowSize(window.Handle, size.Width, size.Height);
        int center = (int)WindowPosCentered();
        SetWindowPosition(window.Handle, center, center);
        RaiseWindow(window.Handle);
        SyncWindow(window.Handle);
        PumpEvents();
        var mode = GetCurrentDisplayMode(GetDisplayForWindow(window.Handle));
        string? resolution = mode == null ? null : $"{mode.Value.W}x{mode.Value.H}";
        double? refresh = mode?.RefreshRate > 0 ? mode.Value.RefreshRate : null;
        if (scene == null)
        {
            result.Resolution = resolution;
            result.Drawable = GetWindowSizeInPixels(window.Handle, out int w, out int h) ? $"{w}x{h}" : null;
            result.GpuDebug = device.DebugMode;
            result.RefreshHz = refresh;
            result.IdentifyAdapter(window.Device, device.DriverVersion);
            result.Driver = window.Driver;
        }
        else if ((result.Gpu ?? "unknown") != window.Device || result.Resolution != resolution || result.RefreshHz != refresh)
            invalid = "Display or adapter changed";
    }

    internal FrameDevice Device => device;
    internal bool CaptureFirst() => window.Present(scene!.Frame, true, out var frame) && frame != null;

    public Cycle64Check CheckCycle64()
    {
        var actual = device.Render(scene!.Frame, size.Width, size.Height);
        var expected = device.Render(Scene.TintedCycle(device), size.Width, size.Height);
        if (actual.DrawCalls != 2500 || expected.DrawCalls != 1)
            throw new InvalidOperationException("Expected 2500 cycle64 batches and one reference batch.");
        return Cycle64Check.Compare(actual.Rgba, expected.Rgba);
    }

    public bool Present() => window.Present(scene!.Frame);

    public string? Check()
    {
        string? eventReason = null;
        while (PollEvent(out var ev))
        {
            switch ((EventType)ev.Type)
            {
                case EventType.Quit: throw new OperationCanceledException();
                case EventType.WindowCloseRequested:
                    if (ev.Window.WindowID == GetWindowID(window.Handle)) throw new OperationCanceledException();
                    break;
                case EventType.WindowMinimized:
                case EventType.WindowOccluded:
                case EventType.WindowFocusLost:
                case EventType.WindowHidden:
                case EventType.WindowDisplayChanged:
                    if (ev.Window.WindowID == GetWindowID(window.Handle)) eventReason = ((EventType)ev.Type).ToString();
                    break;
            }
        }
        GetWindowSizeInPixels(window.Handle, out int w, out int h);
        if (window.Suspended) return "Minimized, hidden or occluded";
        if (w != size.Width || h != size.Height) return $"Drawable changed to {w}x{h}";
        if (GetDisplayBounds(GetDisplayForWindow(window.Handle), out var bounds))
        {
            GetWindowPosition(window.Handle, out int x, out int y);
            GetWindowSize(window.Handle, out int width, out int height);
            if (x < bounds.X || y < bounds.Y || x + width > bounds.X + bounds.W || y + height > bounds.Y + bounds.H)
                return "Window outside display";
        }
        if ((GetWindowFlags(window.Handle) & WindowFlags.InputFocus) == 0) return "Covered or lost focus";
#if WINDOWS
        nint hwnd = GetPointerProperty(GetWindowProperties(window.Handle), Props.WindowWin32HWNDPointer, 0);
        if (Covered(hwnd, size)) return "Covered window";
#endif
        return invalid ?? eventReason;
    }

    // Deliberately cover the measured surface with a second real window for the CI probe.
    public void Cover()
    {
        GetWindowPosition(window.Handle, out int x, out int y);
        cover = CreateWindow("Cover", size.Width, size.Height, WindowFlags.AlwaysOnTop | WindowFlags.Borderless);
        if (cover == 0) throw new InvalidOperationException("Cannot open cover");
        SetWindowPosition(cover, x, y);
        RaiseWindow(cover);
        SyncWindow(cover);
        Delay(180);
    }

    public void Dispose()
    {
        if (cover != 0) DestroyWindow(cover);
        window.Dispose();
    }

#if WINDOWS
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] static extern bool ClientToScreen(nint hwnd, ref Point point);
    internal static bool Covered(nint hwnd, Size size)
    {
        Point origin = default;
        if (hwnd == 0 || !ClientToScreen(hwnd, ref origin)) return true;
        for (int y = 1; y <= 5; y += 2)
        for (int x = 1; x <= 5; x += 2)
            if (WindowFromPoint(new(origin.X + size.Width * x / 6, origin.Y + size.Height * y / 6)) != hwnd) return true;
        return false;
    }
#endif
}

#if WINDOWS
internal sealed class Legacy : IDisplay, IMessageFilter
{
    readonly CityView? city;
    readonly SkyView? sky;
    readonly GameWindow window;
    readonly Size size;
    public bool? Vsync => null;
    public int? Calls => null; // One Frame2D command need not be one native call.

    public Legacy(string game, Scene scene, bool quick)
    {
        if (game == "Sunpost") city = new CityView();
        if (game == "Skyway") sky = SkyView.Open("auto", null);
        size = quick ? new(320, 180) : new(1920, 1080);
        void Paint(Graphics g)
        {
            if (city != null) city.Paint(g, scene.Frame);
            else if (sky != null) sky.Paint(g, scene.Sky, scene.Frame);
            else FrameRenderer.Draw(g, scene.Frame);
        }
        window = new GameWindow("DesktopCheck", scene.Canvas, 60, _ => { }, Paint, () => { })
        {
            FormBorderStyle = FormBorderStyle.None, MinimumSize = Size.Empty,
            ClientSize = size, StartPosition = FormStartPosition.CenterScreen
        };
        Application.AddMessageFilter(this);
        window.Show();
        window.BringToFront();
        window.Activate();
    }

    // Suppress the ordinary timer pump during manual replay. Otherwise it schedules extra paints.
    public bool PreFilterMessage(ref Message m) => m.Msg == 0x0113; // WM_TIMER

    public string? Check()
    {
        Application.DoEvents();
        if (window.IsDisposed) throw new OperationCanceledException();
        if (window.WindowState == FormWindowState.Minimized || !window.Visible) return "Minimized or hidden";
        if (!window.ContainsFocus || Display.Covered(window.Handle, size)) return "Covered or lost focus";
        return window.ClientSize != size ? "Window resized" : null;
    }

    public bool Present()
    {
        window.Refresh();
        return true;
    }

    public void Dispose()
    {
        Application.RemoveMessageFilter(this);
        window.Dispose();
        city?.Dispose();
        sky?.Dispose();
    }
}
#endif
