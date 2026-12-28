using System.Drawing;
using System.Numerics;

namespace Engine.Rendering;

public enum Shape { Rectangle, Polygon, Lines, Ellipse, Arc, Sprite, Text, LinearGradient, RadialGradient }
public enum Alignment { Near, Center, Far }

public sealed record Lettering(string Value, string Font, float Size, bool Bold, Alignment Align, bool PointAnchor)
{
    internal bool CanvasMetrics { get; init; }
    internal string? MeasurementError { get; init; }
}
public readonly record struct GradientStop(float Position, Color Color);
public sealed record Gradient(Color EndColor, float Angle, PointF? Start, PointF? End)
{
    public ReadOnlyMemory<GradientStop> Stops { get; init; }
}

/// <summary>Each layer is relative to its parent. A clip stays in the space in which it was set.</summary>
public sealed record Layer(Layer? Parent, Matrix3x2 Local, RectangleF? Clip, float? Degrees)
{
    private Layer? _parent = Parent;
    private Matrix3x2 _local = Local;
    private bool? _smooth = Parent?.Smooth;
    private bool? _pixelated = Parent?.Pixelated;

    public Layer? Parent { get => _parent; init => _parent = value; }
    public Matrix3x2 Local { get => _local; init => _local = value; }
    public Matrix3x2 World { get; private set; } = Local * (Parent?.World ?? Matrix3x2.Identity);
    public bool? Smooth { get => _smooth; init => _smooth = value; }
    public bool? Pixelated { get => _pixelated; init => _pixelated = value; }

    // Only rotation layers owned by one frame's pool are rebound, after Begin clears its commands.
    internal void ReuseParticleRotation(Layer parent, Matrix3x2 local)
    {
        _parent = parent;
        _local = local;
        World = local * parent.World;
        _smooth = parent.Smooth;
        _pixelated = parent.Pixelated;
    }
}

/// <summary>Local logical pixels, clockwise degrees and a stroke width of zero for filled shapes.</summary>
public readonly record struct DrawCommand(Shape Kind, RectangleF Box, Color Color)
{
    internal Size Viewport { get; init; }
    public string? Entity { get; internal init; }
    public string? Name { get; internal init; }
    public Layer? Layer { get; internal init; }
    public Matrix3x2 World => Layer?.World ?? Matrix3x2.Identity;
    public float Stroke { get; init; }
    public ReadOnlyMemory<float> Dashes { get; init; }
    public ReadOnlyMemory<PointF> Points { get; init; }
    public float Start { get; init; }
    public float Sweep { get; init; }
    public Gradient? Gradient { get; init; }
    public Lettering? Text { get; init; }
    public string? Image { get; init; }
    public string? Clip { get; init; }
    public int ClipIndex { get; init; }
    public RectangleF Source { get; init; }
    public bool FlipX { get; init; }
    public bool FlipY { get; init; }
    internal bool UiLabel { get; init; }
}

/// <summary>Reusable display list. Only the portable System.Drawing.Primitives value types are used.</summary>
public sealed partial class Frame2D
{
    private readonly List<DrawCommand> _commands = [];
    private Scope? _scope;
    private Scope? _element;
    private bool _recording;

    internal CanvasView? View { get; set; }
    /// <summary>With expansion enabled, read before Begin in either drawing callback.</summary>
    public Size CanvasSize => View?.Canvas ?? new Size(Width, Height);

    public int Width { get; private set; }
    public int Height { get; private set; }
    public SpriteImages? Images { get; init; }
    public int Count => _commands.Count;
    public DrawCommand this[int index] => _commands[index];

    public void Begin(int width, int height)
    {
        if (_recording) throw Error("frame", "already recording");
        if (View is { Canvas: var expected } && (width != expected.Width || height != expected.Height))
            throw new ArgumentException($"Frame2D.Begin received {width}x{height}, expected {expected.Width}x{expected.Height}. Use frame.CanvasSize.");
        _commands.Clear();
        _nextParticleLayer = 0;
        if (width <= 0) throw Error("width");
        if (height <= 0) throw Error("height");
        Width = width;
        Height = height;
        _recording = true;
    }

    public void End(Func<string, bool>? entityExists = null)
    {
        CheckRecording();
        _recording = false;
        if (_scope is { } open)
        {
            _scope = null;
            throw new InvalidOperationException($"command {open.Index} {open.Field}: unclosed scope");
        }
        if (entityExists == null) return;
        for (int i = 0; i < Count; ++i)
            if (_commands[i].Entity is { } id && !entityExists(id))
                throw new InvalidOperationException($"command {i} entity: unknown ID '{id}'");
    }

    private sealed class Scope(Frame2D owner, Scope? previous, string scopeKind, Layer? layer,
        string? entity, string? name) : IDisposable
    {
        public int Index { get; private set; } = owner.Count;
        public string Field => scopeKind;
        public Layer? Layer { get; private set; } = layer ?? previous?.Layer;
        public string? Entity { get; } = entity ?? previous?.Entity;
        public string? Name { get; private set; } = name ?? previous?.Name;

        public void Reopen(string label, Layer? clip)
        {
            Index = owner.Count;
            Name = label;
            Layer = clip;
        }

        public void Dispose()
        {
            if (owner._scope != this) throw owner.Error(scopeKind, "scopes must close in reverse order");
            owner._scope = previous;
        }
    }

    private IDisposable Push(string field, Layer? layer, string? entity = null, string? name = null)
    {
        CheckRecording();
        return _scope = new(this, _scope, field, layer, entity, name);
    }

    public IDisposable Group(string? entity = null, string? name = null, bool? smooth = null, bool? pixelated = null)
    {
        var parent = _scope?.Layer;
        Layer? style = smooth == null && pixelated == null ? null :
            new Layer(parent, Matrix3x2.Identity, null, null)
            {
                Smooth = smooth ?? parent?.Smooth,
                Pixelated = pixelated ?? parent?.Pixelated
            };
        return Push("group", style, entity, name);
    }

    // The layout owns this scope and disposes it before the next sibling. Never reuse
    // public Group handles or mutate layers referenced by previously recorded commands.
    internal IDisposable ElementGroup(string name, Rectangle? clip, ref Layer? cached)
    {
        CheckRecording();
        var parent = _scope?.Layer;
        if (clip is { } bounds && (cached?.Clip != (RectangleF)bounds || cached.Parent != parent))
            cached = new(parent, Matrix3x2.Identity, bounds, null);
        var layer = clip.HasValue ? cached : parent;
        if (_scope != null) return Push("group", layer, name: name);
        _element ??= new(this, null, "group", null, null, null);
        _element.Reopen(name, layer);
        return _scope = _element;
    }

    internal void Caption(Lettering text, RectangleF box, Color color) =>
        Add(new(Shape.Text, box, color) { Text = text, UiLabel = true });

    public IDisposable Clip(RectangleF box)
    {
        CheckBox(box, "clip.");
        return Push("clip", new(_scope?.Layer, Matrix3x2.Identity, box, null));
    }

    public IDisposable Translate(float x, float y) => Transform(Matrix3x2.CreateTranslation(x, y));
    public IDisposable Transform(Matrix3x2 matrix) => Transform(matrix, null);
    public IDisposable Rotate(float degrees) =>
        Transform(Matrix3x2.CreateRotation(degrees * (MathF.PI / 180)), degrees);

    private IDisposable Transform(Matrix3x2 matrix, float? degrees)
    {
        var layer = new Layer(_scope?.Layer, matrix, null, degrees);
        var m = layer.World;
        if (!float.IsFinite(m.M11) || !float.IsFinite(m.M12) || !float.IsFinite(m.M21) ||
            !float.IsFinite(m.M22) || !float.IsFinite(m.M31) || !float.IsFinite(m.M32))
            throw Error("transform");
        return Push("transform", layer);
    }

    public void Rectangle(RectangleF box, Color color, float stroke = 0) =>
        Add(new(Shape.Rectangle, box, color) { Stroke = stroke });

    public void Ellipse(RectangleF box, Color color, float stroke = 0, float[]? dashes = null) =>
        Add(new(Shape.Ellipse, box, color) { Stroke = stroke, Dashes = Pattern(dashes, stroke) });

    public void Arc(RectangleF box, float start, float sweep, Color color, float width)
    {
        if (!float.IsFinite(start)) throw Error("start");
        if (!float.IsFinite(sweep)) throw Error("sweep");
        if (width <= 0) throw Error("stroke");
        Add(new(Shape.Arc, box, color) { Start = start, Sweep = sweep, Stroke = width });
    }

    public void Polygon(Color color, params PointF[] points) =>
        Add(new(Shape.Polygon, default, color) { Points = Path(points, 3) });

    public void Lines(Color color, float width, PointF[] points, float[]? dashes = null)
    {
        if (width <= 0) throw Error("stroke");
        Add(new(Shape.Lines, default, color) { Stroke = width, Points = Path(points, 2), Dashes = Pattern(dashes, width) });
    }

    public void LinearGradient(RectangleF box, Color start, Color end, float angle)
    {
        if (!float.IsFinite(angle)) throw Error("angle");
        Add(new(Shape.LinearGradient, box, start) { Gradient = new(end, angle, null, null) });
    }

    public void LinearGradient(RectangleF box, float angle, params GradientStop[] stops)
    {
        if (!float.IsFinite(angle)) throw Error("angle");
        if (stops == null || stops.Length < 2 || stops[0].Position != 0 || stops[^1].Position != 1)
            throw Error("stops", "expected positions from 0 to 1");
        for (int i = 1; i < stops.Length; ++i)
            if (!float.IsFinite(stops[i].Position) || stops[i].Position <= stops[i - 1].Position)
                throw Error($"stops[{i}].position", "expected increasing positions");
        var gradient = new Gradient(stops[^1].Color, angle, null, null) { Stops = (GradientStop[])stops.Clone() };
        Add(new(Shape.LinearGradient, box, stops[0].Color) { Gradient = gradient });
    }

    public void LinearGradient(RectangleF box, Color start, Color end, PointF from, PointF to)
    {
        if (!Finite(from) || !Finite(to) || from == to) throw Error("gradient.points");
        Add(new(Shape.LinearGradient, box, start) { Gradient = new(end, 0, from, to) });
    }

    public void RadialGradient(RectangleF box, Color center, Color edge) =>
        Add(new(Shape.RadialGradient, box, center) { Gradient = new(edge, 0, null, null) });

    public void Text(string value, RectangleF box, string font, float size, Color color,
        bool bold = false, Alignment align = Alignment.Center, bool pointAnchor = false)
    {
        if (value == null) throw Error("text");
        if (string.IsNullOrWhiteSpace(font)) throw Error("font");
        if (!float.IsFinite(size) || size <= 0) throw Error("size");
        if (!Enum.IsDefined(align)) throw Error("align");
        Add(new(Shape.Text, box, color) { Text = new(value, font, size, bold, align, pointAnchor) });
    }

    public void Sprite(string image, RectangleF source, RectangleF destination,
        bool flipX = false, bool flipY = false, Color? tint = null)
    {
        Images?.Resolve(image, source, Count, _scope?.Entity);
        if (string.IsNullOrWhiteSpace(image)) throw Error("image");
        CheckBox(source, "source.");
        Add(new(Shape.Sprite, destination, tint ?? Color.White)
            { Image = image, Source = source, FlipX = flipX, FlipY = flipY });
    }

    /// <summary>Draw a whole manifest image or a named region, e.g. hero/idle.</summary>
    public void SpriteRegion(string name, RectangleF destination, bool flipX = false, bool flipY = false, Color? tint = null)
    {
        var area = Images?.Resolve(name, null, Count, _scope?.Entity)
            ?? throw new SpriteImageException(Count, _scope?.Entity, name, [], "no image manifest");
        Add(new(Shape.Sprite, destination, tint ?? Color.White)
            { Image = area.Image, Source = area.Source, FlipX = flipX, FlipY = flipY });
    }

    public void SpriteClip(string name, long elapsedTicks, int tickRate, RectangleF destination,
        bool flipX = false, bool flipY = false, Color? tint = null)
    {
        var (image, clip) = Images?.ResolveClip(name, Count, _scope?.Entity)
            ?? throw new SpriteImageException(Count, _scope?.Entity, name, [], "no image manifest");
        int index = clip.IndexAt(elapsedTicks, tickRate);
        var area = clip[index].Source;
        Add(new(Shape.Sprite, destination, tint ?? Color.White)
        {
            Image = image, Source = new(area.X, area.Y, area.Width, area.Height), FlipX = flipX, FlipY = flipY,
            Clip = name, ClipIndex = index
        });
    }

    private void Add(DrawCommand command)
    {
        CheckRecording();
        CheckBox(command.Box);
        if (!float.IsFinite(command.Stroke) || command.Stroke < 0) throw Error("stroke");
        _commands.Add(command with
        {
            Viewport = new(Width, Height), Layer = _scope?.Layer, Entity = _scope?.Entity, Name = _scope?.Name
        });
    }

    private void CheckRecording()
    {
        if (!_recording) throw Error("frame", "call Begin first");
    }

    private InvalidOperationException Error(string field, string reason = "invalid value") =>
        new($"command {Count} {field}: {reason}");

    private void CheckBox(RectangleF box, string prefix = "")
    {
        if (!float.IsFinite(box.X)) throw Error(prefix + "x");
        if (!float.IsFinite(box.Y)) throw Error(prefix + "y");
        if (!float.IsFinite(box.Right) || box.Width < 0) throw Error(prefix + "width");
        if (!float.IsFinite(box.Bottom) || box.Height < 0) throw Error(prefix + "height");
    }

    private static bool Finite(PointF p) => float.IsFinite(p.X) && float.IsFinite(p.Y);

    private PointF[] Path(PointF[] points, int minimum)
    {
        if (points == null || points.Length < minimum || !points.All(Finite)) throw Error("points");
        return (PointF[])points.Clone();
    }

    private float[] Pattern(float[]? dashes, float stroke)
    {
        if (dashes == null) return [];
        if (stroke == 0 || dashes.Length == 0 || dashes.Any(d => !float.IsFinite(d) || d <= 0))
            throw Error("dashes");
        return (float[])dashes.Clone();
    }
}
