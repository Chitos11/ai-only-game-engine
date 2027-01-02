using System.Drawing;
using Engine.Rendering;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>Logical window units, drawable pixels and the game's fitted canvas.</summary>
public static class WindowCoordinates
{
    public static PointF? Pointer(PointF point, Size window, Size drawable, Size canvas)
    {
        if (window.Width <= 0 || window.Height <= 0 || drawable.Width <= 0 || drawable.Height <= 0 ||
            canvas.Width <= 0 || canvas.Height <= 0) return null;
        double scale = Math.Min((double)drawable.Width / canvas.Width, (double)drawable.Height / canvas.Height);
        double x = ((double)point.X * drawable.Width / window.Width - (drawable.Width - canvas.Width * scale) / 2) / scale;
        double y = ((double)point.Y * drawable.Height / window.Height - (drawable.Height - canvas.Height * scale) / 2) / scale;
        return x >= 0 && y >= 0 && x < canvas.Width && y < canvas.Height ? new PointF((float)x, (float)y) : null;
    }
}

internal sealed class WindowSurface : IDisposable
{
    const string NoDisplay = "Play needs a visible desktop. Use render --out frame.png without a display. " +
        "Use --help to list commands.";
    readonly Action<string> warn;
    readonly Action<FrameDevice>? registerImages;
    readonly bool sync;
    FrameDevice? device;
    bool video, textWarning, syncWarning, restored, fullscreen;
    int failures;

    public nint Handle { get; private set; }
    public bool Vsync { get; private set; }
    // A close event can follow device loss before another frame is presented.
    public string Driver { get; private set; } = "";
    public string Device { get; private set; } = "";
    public bool Suspended => (GetWindowFlags(Handle) & (WindowFlags.Minimized | WindowFlags.Occluded | WindowFlags.Hidden)) != 0;

    public WindowSurface(string title, Size size, bool sync, Action<string> warn, Action<FrameDevice>? registerImages = null)
    {
        this.warn = warn;
        this.sync = sync;
        this.registerImages = registerImages;
        if (OperatingSystem.IsLinux() && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")) &&
            string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
            throw new InvalidDataException(NoDisplay);
        try
        {
            video = InitSubSystem(InitFlags.Video);
            if (!video || GetCurrentVideoDriver() is null or "dummy" or "offscreen")
                throw new InvalidDataException(NoDisplay);
            var mode = OperatingSystem.IsAndroid() ? WindowFlags.Fullscreen : WindowFlags.Resizable;
            Handle = CreateWindow(title, size.Width, size.Height, mode | WindowFlags.HighPixelDensity);
            if (Handle == 0) throw new InvalidDataException(NoDisplay + " " + GetError());
            Open();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Dispose();
            throw new InvalidDataException("Cannot open game window. " + e.Message, e);
        }
    }

    void Open()
    {
        device = new FrameDevice();
        Vsync = device.Attach(Handle, sync);
        if (Vsync && !sync && !syncWarning)
        {
            syncWarning = true;
            warn("This display requires VSync. Leaving VSync enabled.");
        }
        registerImages?.Invoke(device);
        Offscreen.RegisterFonts(device, AppContext.BaseDirectory);
        Driver = device.Backend;
        Device = device.DeviceName;
    }

    internal bool TryFit(Frame2D frame, CanvasExpansion expansion, out Size logical)
    {
        GetWindowSize(Handle, out int w, out int h);
        GetWindowSizeInPixels(Handle, out int width, out int height);
        logical = new(w, h);
        if (w <= 0 || h <= 0 || width <= 0 || height <= 0) return false;
        frame.View = expansion.Fit(new(width, height));
        return true;
    }

    public PointF? Pointer(Size canvas)
    {
        GetMouseState(out float x, out float y);
        return Pointer(new PointF(x, y), canvas);
    }

    public PointF? Pointer(PointF point, Size canvas)
    {
        GetWindowSize(Handle, out int w, out int h);
        GetWindowSizeInPixels(Handle, out int width, out int height);
        return WindowCoordinates.Pointer(point, new(w, h), new(width, height), canvas);
    }

    public void ToggleFullscreen()
    {
        if (OperatingSystem.IsAndroid()) return;
        if (SetWindowFullscreen(Handle, !fullscreen)) fullscreen = !fullscreen;
        else warn("Could not switch fullscreen mode. " + GetError());
    }

    public void Invalidate()
    {
        device?.Dispose();
        device = null;
    }

    internal FrameDevice Renderer
    {
        get
        {
            if (device != null) return device;
            try { Open(); }
            catch { Invalidate(); throw; }
            restored = true;
            return device!;
        }
    }

    public bool Present(Frame2D frame) => Present(frame, false, out _);

    internal bool Present(Frame2D frame, bool capture, out FramePixels? pixels)
    {
        pixels = null;
        if (Suspended) return false;
        while (true)
        {
            bool opening = device == null;
            try
            {
                var renderer = Renderer;
                if (!renderer.Present(frame, capture, out pixels)) return false;
                failures = 0;
                if (restored)
                {
                    restored = false;
                    warn("Graphics device restored. Reloaded images and fonts.");
                }
                if (renderer.TextIncomplete && !textWarning)
                {
                    textWarning = true;
                    warn("Some text could not be displayed. Check fonts and text boxes with render.");
                }
                return true;
            }
            catch (Exception ex) when (ex is DeviceFailure || opening && ex is not OutOfMemoryException)
            {
                Invalidate();
                if (++failures >= 3) throw new InvalidOperationException("Graphics device lost. " + ex.Message, ex);
            }
        }
    }

    public void Dispose()
    {
        Invalidate();
        if (Handle != 0) DestroyWindow(Handle);
        Handle = 0;
        if (video) QuitSubSystem(InitFlags.Video);
        video = false;
    }
}
