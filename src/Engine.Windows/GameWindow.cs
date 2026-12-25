using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.ExceptionServices;
using Engine.Core;
using Engine.Controls;

namespace Engine.Windows;

/// <summary>A Windows presentation host. Game time advances only in the step callback.</summary>
public sealed class GameWindow : Form
{
    private readonly HashSet<Keys> _keys = [];
    private readonly HashSet<Keys> _pressed = [];
    private Point? _pointer;
    private PointF? _click;
    public bool Pressed(Keys key) => _pressed.Contains(key);
    [System.ComponentModel.DefaultValue(Keys.Escape)]
    public Keys? CloseKey { get; set; } = Keys.Escape;
    [System.ComponentModel.DefaultValue(Keys.R)]
    public Keys? RestartKey { get; set; } = Keys.R;
    public PointF? Pointer => _pointer.HasValue ? Map(_pointer.Value) : null;
    public bool Clicked(RectangleF target) => _click.HasValue && target.Contains(_click.Value);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 8 };
    private readonly Stopwatch _watch = new();
    private readonly FixedStepClock _clock;
    private readonly Size _canvas;
    private readonly Action<IReadOnlySet<Keys>> _step;
    private readonly Action<Graphics> _draw;
    private readonly Action _reset;
    private WindowsControls? _controls;

    /// <summary>Run a mapped game. The restart and close buttons replace the legacy shortcut keys.</summary>
    public static GameWindow WithControls<T>(string title, Size canvas, int tickRate, InputProfile<T> profile,
        Action<ControlState, T> step, Action<Graphics> draw, Action reset) where T : struct
    {
        var state = profile.Load();
        // The host uses these buttons even if the game didn't declare them in its profile.
        _ = state.Down("restart");
        _ = state.Down("close");
        return new GameWindow(title, canvas, tickRate, _ => step(state, profile.Resolve(state)), draw, reset)
        {
            CloseKey = null, RestartKey = null, _controls = new WindowsControls(state)
        };
    }

    public GameWindow(string title, Size canvas, int tickRate, Action<IReadOnlySet<Keys>> step,
        Action<Graphics> draw, Action reset)
    {
        _canvas = canvas;
        _step = step;
        _draw = draw;
        _reset = reset;
        _clock = new FixedStepClock(tickRate);
        Text = title;
        DoubleBuffered = true;
        ResizeRedraw = true;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new(600, 400);
        var area = Screen.PrimaryScreen?.WorkingArea.Size ?? canvas;
        float fit = MathF.Min(1, MathF.Min(0.94f * area.Width / canvas.Width, 0.88f * area.Height / canvas.Height));
        ClientSize = new((int)(canvas.Width * fit), (int)(canvas.Height * fit));
        _timer.Tick += (_, _) => Pump();
        Activated += (_, _) => { _watch.Restart(); _timer.Start(); };
        Deactivate += (_, _) =>
        {
            _timer.Stop();
            _keys.Clear();
            ClearEdges();
            _controls?.State.Reset();
            _clock.Reset();
        };
        MouseMove += (_, e) => _pointer = e.Location;
        MouseLeave += (_, _) => _pointer = null;
        MouseDown += (_, e) =>
        {
            _pointer = e.Location;
            if (e.Button == MouseButtons.Left) _click = Map(e.Location);
        };
    }

    /// <summary>Forward WinForms callback failures to the game CLI after exiting the message loop.</summary>
    public void Run()
    {
        ExceptionDispatchInfo? fault = null;
        void OnFailure(object sender, ThreadExceptionEventArgs e)
        {
            fault ??= ExceptionDispatchInfo.Capture(e.Exception);
            Application.ExitThread();
        }
        Application.ThreadException += OnFailure;
        try { Application.Run(this); }
        finally { Application.ThreadException -= OnFailure; }
        fault?.Throw();
    }

    private PointF? Map(Point point) => ClientSize.Width > 0 && ClientSize.Height > 0
        ? Viewport.Fit(ClientSize, _canvas).Pointer(point) : null;

    private void ClearEdges()
    {
        _pressed.Clear();
        _click = null;
    }

    private void Pump()
    {
        var elapsed = _watch.Elapsed;
        _watch.Restart();
        if (WindowState == FormWindowState.Minimized) return;
        // Ignore long host stalls, e.g. dragging the window or waking the computer.
        Advance(TimeSpan.FromMilliseconds(Math.Min(250, elapsed.TotalMilliseconds)));
    }

    private void Advance(TimeSpan elapsed)
    {
        int steps = _clock.Advance(elapsed);
        for (int i = 0; i < steps; i++)
        {
            if (_controls != null)
            {
                _controls.Poll(_keys, _pressed, Environment.TickCount64, static () => Gamepad.Read());
                if (_controls.State.Pressed("close")) { Close(); return; }
                if (_controls.State.Pressed("restart")) { Restart(); return; }
            }
            _step(_keys);
            ClearEdges();
        }
        if (steps > 0) Invalidate();
    }

    // Mapped keys (including Tab, Enter, Alt and F10) belong to the game, not dialog navigation.
    private bool IsMappedKey(Keys data) => _controls != null && WindowsControls.Supports(data);

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Reserve Alt+F4 before mapped keys consume it. Posted Alt messages only update our key set.
        if (_controls != null && (keyData & Keys.KeyCode) == Keys.F4 &&
            ((keyData & Keys.Alt) != 0 || _keys.Contains(Keys.Menu)))
        {
            Close();
            return true;
        }
        return !IsMappedKey(keyData) && base.ProcessCmdKey(ref msg, keyData);
    }

    protected override bool IsInputKey(Keys keyData) => IsMappedKey(keyData) ||
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    private void Restart()
    {
        ClearEdges();
        _controls?.State.ClearEdges();
        _clock.Reset();
        _reset();
        Invalidate();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == CloseKey) { Close(); return; }
        bool firstPress = _keys.Add(e.KeyCode);
        if (firstPress) _pressed.Add(e.KeyCode);
        if (firstPress && e.KeyCode == RestartKey) Restart();
        if (IsMappedKey(e.KeyCode)) e.Handled = true;
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        _keys.Remove(e.KeyCode);
        if (IsMappedKey(e.KeyCode)) e.Handled = true;
        base.OnKeyUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var g = e.Graphics;
        g.Clear(Color.FromArgb(6, 10, 20));
        var view = Viewport.Fit(ClientSize, _canvas);
        g.TranslateTransform(view.Left, view.Top);
        g.ScaleTransform(view.Scale, view.Scale);
        g.SetClip(new Rectangle(Point.Empty, _canvas));
        PaintFrame(g, _draw);
    }

    public static void SavePng(Size canvas, string path, Action<Graphics> draw)
    {
        using var frame = new Bitmap(canvas.Width, canvas.Height);
        using (var g = Graphics.FromImage(frame)) PaintFrame(g, draw);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        frame.Save(path, ImageFormat.Png);
    }

    private static void PaintFrame(Graphics g, Action<Graphics> draw)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        draw(g);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
