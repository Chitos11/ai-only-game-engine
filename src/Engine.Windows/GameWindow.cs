using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using Engine.Core;

namespace Engine.Windows;

/// <summary>A Windows presentation host. Game time advances only in the step callback.</summary>
public sealed class GameWindow : Form
{
    private readonly HashSet<Keys> _keys = [];
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 8 };
    private readonly Stopwatch _watch = new();
    private readonly FixedStepClock _clock;
    private readonly Size _canvas;
    private readonly Action<IReadOnlySet<Keys>> _step;
    private readonly Action<Graphics> _draw;
    private readonly Action _reset;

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
        Deactivate += (_, _) => { _timer.Stop(); _keys.Clear(); _clock.Reset(); };
    }

    private void Pump()
    {
        var elapsed = _watch.Elapsed;
        _watch.Restart();
        if (WindowState == FormWindowState.Minimized) return;
        // Ignore long host stalls, e.g. dragging the window or waking the computer.
        int steps = _clock.Advance(TimeSpan.FromMilliseconds(Math.Min(250, elapsed.TotalMilliseconds)));
        for (int i = 0; i < steps; i++) _step(_keys);
        if (steps > 0) Invalidate();
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Close(); return; }
        if (_keys.Add(e.KeyCode) && e.KeyCode == Keys.R)
        {
            _clock.Reset();
            _reset();
            Invalidate();
        }
        base.OnKeyDown(e);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        _keys.Remove(e.KeyCode);
        base.OnKeyUp(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
        var g = e.Graphics;
        g.Clear(Color.FromArgb(6, 10, 20));
        float s = Math.Min((float)ClientSize.Width / _canvas.Width, (float)ClientSize.Height / _canvas.Height);
        g.TranslateTransform((ClientSize.Width - _canvas.Width * s) / 2, (ClientSize.Height - _canvas.Height * s) / 2);
        g.ScaleTransform(s, s);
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
