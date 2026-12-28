using System.Drawing;
using Engine.Rendering;

namespace Engine.Cli;

internal readonly record struct UiLength(int? Pixels, decimal? Percent)
{
    public bool Fill => Pixels == null && Percent == null;
    public int Resolve(int available) => Pixels ?? (Percent is decimal p ? (int)(available * p / 100) : available);
}

public sealed partial class UiElement
{
    internal UiElement(string name, string kind) => (Name, Kind) = (name, kind);
    public string Name { get; }
    public string Kind { get; }
    public Rectangle Bounds { get; internal set; }
    public bool Visible { get; internal set; }
    public bool Enabled { get; internal set; }
    public bool WindowOnly { get; internal set; }
    public bool Hovered { get; internal set; }
    public bool Focused { get; internal set; }
    public bool Pressed { get; internal set; }
    public bool CanPress => Reason == null;
    public string? Reason { get; internal set; } = "unarranged";
    public Rectangle VisibleBounds { get; internal set; }
    internal UiRow? Row;
    internal UiList? List, Thumb;
    internal string? Field;
    internal Lettering? Caption;
    internal Layer? ClipLayer;
    internal bool CanFocus;
    internal TextField? Input;
    internal UiElement? Submit;
    internal bool Interactive => Kind == "button" || Input != null;
    internal bool Show = true, Enable = true;

    internal void Inherit(bool visible, bool enabled)
    {
        Visible = visible && Show;
        Enabled = enabled && Enable;
        if (!Visible) Input?.Discard();
        else Input?.ValidateBinding(Name);
        if (Visible && TextKey != null) _ = Text;
    }

    internal string? BindingReason => !Visible ? "hidden" :
        !Enabled && (Interactive || Row != null) ? "disabled" : null;

    internal void Bind(string? text, bool visible, bool enabled, bool windowOnly)
    {
        if (windowOnly && Kind != "button") throw new ArgumentException($"'{Name}' is not a button.");
        if (Input != null)
        {
            Input.Bound = text ?? "";
            text = null; // textKey is the empty-field prompt, never the bound value.
        }
        this.text = text;
        missingArgument = null;
        TextKey = text == null ? DeclaredKey : null;
        Show = visible;
        Enable = enabled;
        WindowOnly = windowOnly;
    }
    internal bool Horizontal, Blocks;
    internal int X, Y, Padding, Gap;
    internal UiLength Width, Height;
    internal string Anchor = "topLeft", Align = "start";
    internal Dictionary<string, string> Next = new(StringComparer.Ordinal);
    internal readonly List<UiElement> Children = [];
}

/// <summary>One reusable layout per view. Rectangles are in logical canvas pixels and file order is paint order.</summary>
public sealed partial class UiLayout
{
    internal const int MaxPixels = 1_000_000;
    private readonly UiElement root;
    private readonly List<UiElement> elements = [];
    private readonly Dictionary<string, UiElement> visibleFields = new(StringComparer.Ordinal);
    internal readonly UiElement[] Inputs;
    internal readonly UiList[] Lists;
    private readonly Dictionary<string, UiElement> names;
    private Rectangle screen;
    private bool reuseRows;

    private UiLayout(UiElement[] elements, Dictionary<string, UiElement> names)
    {
        root = elements[0];
        Inputs = elements.Where(e => e.Input != null).ToArray();
        Lists = elements.Select(e => e.List).OfType<UiList>().ToArray();
        this.elements.AddRange(elements);
        this.names = names;
        Elements = this.elements.AsReadOnly();
    }

    public IReadOnlyList<UiElement> Elements { get; }
    public UiElement this[string name] => names.GetValueOrDefault(name) ?? visibleFields.GetValueOrDefault(name) ??
        FindScrolledItem(name) ?? throw new ArgumentException($"Unknown UI element '{name}'. Try " +
            string.Join(", ", ImageError.Suggestions(name, names.Keys).Take(4)) + ".");

    internal void ResetBindings()
    {
        foreach (var element in names.Values) element.Bind(null, true, true, false);
        foreach (var list in Lists)
        {
            list.Source = UiKeys.Empty;
            list.Bind = null;
        }
    }

    private UiElement FieldForBinding(string name)
    {
        if (!names.TryGetValue(name, out var item) && ListField(name) != null)
            throw new ArgumentException($"Set '{name}' with UiRow.Set in the BindList callback.");
        return item ?? this[name];
    }

    public void Set(string name, string? text = null, bool visible = true, bool enabled = true, bool windowOnly = false) =>
        FieldForBinding(name).Bind(text, visible, enabled, windowOnly);

    public void Arrange(Size size)
    {
        if (size.Width is <= 0 or > MaxPixels || size.Height is <= 0 or > MaxPixels)
            throw new ArgumentException($"Canvas dimensions must be between 1 and {MaxPixels}.");
        ArrangeCanvas(size);
    }

    // A valid drawable can expand beyond the limit for explicit layout file coordinates.
    internal void ArrangeCanvas(Size size)
    {
        screen = new(Point.Empty, size);
        elements.Clear();
        visibleFields.Clear();
        Place(root, screen, true, true);
        UpdateTargets();
    }

    // Expansion can consume the whole positive int range. Keep Rectangle.Right/Bottom
    // representable even if a child is pushed off the far edge by an offset.
    private static int Pixel(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private void Place(UiElement item, Rectangle area, bool visible, bool enabled,
        int? column = null, int? row = null, List<UiElement>? detached = null)
    {
        item.Inherit(visible, enabled);
        int w = column ?? item.Width.Resolve(area.Width);
        int h = row ?? item.Height.Resolve(area.Height);
        int dx = column != null ? 0 : item.Anchor switch
        {
            "top" or "center" or "bottom" => (area.Width - w) / 2,
            "topRight" or "right" or "bottomRight" => area.Width - w,
            _ => 0
        };
        int dy = row != null ? 0 : item.Anchor switch
        {
            "left" or "center" or "right" => (area.Height - h) / 2,
            "bottomLeft" or "bottom" or "bottomRight" => area.Height - h,
            _ => 0
        };
        int x = Pixel((long)area.X + dx + item.X), y = Pixel((long)area.Y + dy + item.Y);
        bool large = screen.Width > MaxPixels || screen.Height > MaxPixels;
        if (large)
        {
            w = Math.Min(w, int.MaxValue - Math.Max(0, x));
            h = Math.Min(h, int.MaxValue - Math.Max(0, y));
        }
        else if (x is < -500_000_000 or > 500_000_000 || y is < -500_000_000 or > 500_000_000)
            throw new ArgumentException($"UI position for '{item.Name}' is too large.");
        item.Bounds = item.Visible ? new(x, y, w, h) : Rectangle.Empty;
        (detached ?? elements).Add(item);
        item.Thumb = null;
        item.VisibleBounds = Rectangle.Intersect(item.Row?.Clip ?? screen, item.Bounds);
        if (item.Row != null && detached == null) visibleFields.Add(item.Name, item);
        if (item.Children.Count == 0 && item.List == null) return;
        int pad = item.Padding;
        var inner = new Rectangle(Pixel((long)x + pad), Pixel((long)y + pad),
            Math.Max(0, w - 2 * pad), Math.Max(0, h - 2 * pad));
        if (item.List is { } list)
        {
            list.Begin(item.Visible ? Rectangle.Intersect(inner, screen) : Rectangle.Empty);
            for (int index = list.First; index < list.Stop; index++)
            {
                var copy = list.Materialize(index, out var slot, reuseRows);
                Place(copy.Root, slot, item.Visible, item.Enabled);
                copy.End = elements.Count;
            }
            list.End = elements.Count;
            elements[^1].Thumb = list;
            list.Finish();
            return;
        }
        if (item.Kind != "stack")
        {
            foreach (var child in item.Children) Place(child, inner, item.Visible, item.Enabled, detached: detached);
            return;
        }

        bool horizontal = item.Horizontal;
        int available = horizontal ? inner.Width : inner.Height;
        int count = 0, fills = 0;
        long occupied = 0;
        foreach (var child in item.Children)
        {
            if (!child.Show) continue;
            if (++count > 1) occupied += item.Gap;
            var length = horizontal ? child.Width : child.Height;
            if (length.Fill) ++fills;
            else occupied += length.Resolve(available);
        }
        if (!large && occupied > int.MaxValue / 2) throw new ArgumentException($"Stack '{item.Name}' is too large.");
        int spare = (int)Math.Max(0, available - occupied);
        long position = fills > 0 ? 0 : item.Align switch { "end" => spare, "center" => spare / 2, _ => 0 };
        int remainder = fills == 0 ? 0 : spare % fills;
        foreach (var child in item.Children)
        {
            var length = horizontal ? child.Width : child.Height;
            int extent = !child.Show ? 0 : length.Fill ? spare / fills + (remainder-- > 0 ? 1 : 0)
                : length.Resolve(available);
            var slot = inner;
            if (horizontal) slot.X = Pixel(slot.X + position);
            else slot.Y = Pixel(slot.Y + position);
            Place(child, slot, item.Visible, item.Enabled, horizontal ? extent : null, horizontal ? null : extent, detached);
            if (child.Show) position += (long)extent + item.Gap;
        }
    }

    /// <summary>Return true from paint to replace an element's default commands inside its named group.</summary>
    public void Draw(Frame2D frame, Func<Frame2D, UiElement, bool>? paint = null)
    {
        foreach (var item in elements)
        {
            if (item.Visible && item.Bounds.Width > 0 && item.Bounds.Height > 0)
            {
                using var group = frame.ElementGroup(item.Name, item.Input != null ? item.Bounds : item.Row?.Clip, ref item.ClipLayer);
                if (paint?.Invoke(frame, item) != true) DrawDefault(frame, item);
            }
            if (item.Thumb is { } list && list.Thumb() is { Width: > 0, Height: > 0 } bar)
            {
                using var group = frame.ElementGroup(list.Owner.Name, null, ref list.Owner.ClipLayer);
                frame.Rectangle(bar, Color.FromArgb(180, 215, 228));
            }
        }
    }

    private void DrawDefault(Frame2D frame, UiElement item)
    {
        if (item.Kind is "box" or "stack" or "list")
        {
            frame.Rectangle(item.Bounds, Color.FromArgb(25, 37, 57));
            return;
        }
        if (item.Input != null)
        {
            DrawInput(frame, item);
            return;
        }
        if (item.Kind == "button")
        {
            var fill = !item.Enabled ? Color.FromArgb(52, 64, 82) :
                item.Pressed ? Color.FromArgb(12, 84, 94) :
                item.Hovered ? Color.FromArgb(12, 129, 135) : Color.FromArgb(20, 94, 113);
            frame.Rectangle(item.Bounds, fill);
            if (item.Focused) frame.Rectangle(item.Bounds, Color.FromArgb(255, 204, 100), 2);
        }
        if (item.Text.Length == 0) return;
        frame.Caption(CaptionFor(item), item.Bounds, item.Enabled ? Color.White : Color.LightSlateGray);
    }
}
