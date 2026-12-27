using System.Drawing;
using Engine.Rendering;

namespace Engine.Cli;

internal readonly record struct UiLength(int? Pixels, decimal? Percent)
{
    public bool Fill => Pixels == null && Percent == null;
    public int Resolve(int available) => Pixels ?? (Percent is decimal p ? (int)(available * p / 100) : available);
}

public sealed class UiElement
{
    internal UiElement(string name, string kind) => (Name, Kind) = (name, kind);
    public string Name { get; }
    public string Kind { get; }
    public Rectangle Bounds { get; internal set; }
    public string Text { get; internal set; } = "";
    public bool Visible { get; internal set; }
    public bool Enabled { get; internal set; }
    public bool WindowOnly { get; internal set; }
    public bool Hovered { get; internal set; }
    public bool Focused { get; internal set; }
    public bool Pressed { get; internal set; }
    public bool CanPress => Reason == null;
    public string? Reason { get; internal set; } = "unarranged";
    internal bool Show = true, Enable = true;
    internal bool Horizontal, Blocks;
    internal int X, Y, Padding, Gap;
    internal UiLength Width, Height;
    internal string Anchor = "topLeft", Align = "start";
    internal readonly Dictionary<string, string> Next = new(StringComparer.Ordinal);
    internal readonly List<UiElement> Children = [];
}

/// <summary>One reusable layout per view. Rectangles are in logical canvas pixels and file order is paint order.</summary>
public sealed partial class UiLayout
{
    internal const int MaxPixels = 1_000_000;
    private readonly UiElement[] elements;
    private readonly Dictionary<string, UiElement> names;
    private Rectangle screen;

    private UiLayout(UiElement[] elements, Dictionary<string, UiElement> names)
    {
        this.elements = elements;
        this.names = names;
        Elements = Array.AsReadOnly(elements);
    }

    public IReadOnlyList<UiElement> Elements { get; }
    public UiElement this[string name] => names.TryGetValue(name, out var element) ? element :
        throw new ArgumentException($"Unknown UI element '{name}'. Try " +
            string.Join(", ", ImageError.Suggestions(name, names.Keys).Take(4)) + ".");

    internal void ResetBindings()
    {
        foreach (var element in elements)
        {
            element.Text = "";
            element.Show = element.Enable = true;
            element.WindowOnly = false;
        }
    }

    public void Set(string name, string text = "", bool visible = true, bool enabled = true, bool windowOnly = false)
    {
        var item = this[name];
        if (windowOnly && item.Kind != "button") throw new ArgumentException($"'{name}' is not a button.");
        item.Text = text;
        item.Show = visible;
        item.Enable = enabled;
        item.WindowOnly = windowOnly;
    }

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
        Place(elements[0], screen, true, true);
        UpdateTargets();
    }

    // Expansion can consume the whole positive int range. Keep Rectangle.Right/Bottom
    // representable even if a child is pushed off the far edge by an offset.
    private static int Pixel(long value) => (int)Math.Clamp(value, int.MinValue, int.MaxValue);

    private void Place(UiElement item, Rectangle area, bool visible, bool enabled,
        int? column = null, int? row = null)
    {
        item.Visible = visible && item.Show;
        item.Enabled = enabled && item.Enable;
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
        if (item.Children.Count == 0) return;
        int pad = item.Padding;
        var inner = new Rectangle(Pixel((long)x + pad), Pixel((long)y + pad),
            Math.Max(0, w - 2 * pad), Math.Max(0, h - 2 * pad));
        if (item.Kind != "stack")
        {
            foreach (var child in item.Children) Place(child, inner, item.Visible, item.Enabled);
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
            Place(child, slot, item.Visible, item.Enabled, horizontal ? extent : null, horizontal ? null : extent);
            if (child.Show) position += (long)extent + item.Gap;
        }
    }

    /// <summary>Return true from paint to replace an element's default commands inside its named group.</summary>
    public void Draw(Frame2D frame, Func<Frame2D, UiElement, bool>? paint = null)
    {
        foreach (var item in elements)
        {
            if (!item.Visible || item.Bounds.Width == 0 || item.Bounds.Height == 0) continue;
            using var group = frame.Group(name: item.Name);
            if (paint?.Invoke(frame, item) == true) continue;
            if (item.Kind is "box" or "stack")
                frame.Rectangle(item.Bounds, Color.FromArgb(25, 37, 57));
            else
            {
                if (item.Kind == "button")
                {
                    var fill = !item.Enabled ? Color.FromArgb(52, 64, 82) :
                        item.Pressed ? Color.FromArgb(12, 84, 94) :
                        item.Hovered ? Color.FromArgb(12, 129, 135) : Color.FromArgb(20, 94, 113);
                    frame.Rectangle(item.Bounds, fill);
                    if (item.Focused) frame.Rectangle(item.Bounds, Color.FromArgb(255, 204, 100), 2);
                }
                if (item.Text.Length != 0)
                    frame.Text(item.Text, item.Bounds, "Segoe UI", Math.Min(20, item.Bounds.Height * .65f),
                        item.Enabled ? Color.White : Color.LightSlateGray, item.Kind == "button");
            }
        }
    }
}
