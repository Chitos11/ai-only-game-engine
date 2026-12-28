using System.Drawing;
using Engine.Rendering;

namespace Engine.Cli;

public sealed partial class UiElement
{
    internal const string DefaultFont = "Segoe UI";
    internal string Font = DefaultFont;
    internal float? FontSize;
    internal bool Bold, Wrap, Styled;
    internal TextMetrics? Measurement;
    internal Lettering? Wrapped;

    // Style is immutable after parsing. Keep only the current binding and box,
    // even if a timer supplies a distinct string on every tick.
    internal Lettering Label()
    {
        float size = FontSize ?? Math.Min(20, Bounds.Height * .65f);
        if (Caption == null || Caption.Size != size || Caption.Value != Text)
        {
            var align = Align switch { "start" => Alignment.Near, "end" => Alignment.Far, _ => Alignment.Center };
            Caption = new(Text, Font, size, Bold, align, false) { CanvasMetrics = Styled };
            Measurement = null;
            Wrapped = null;
        }
        return Caption;
    }
}

public sealed partial class UiLayout
{
    internal Func<ITextMeasurer>? OpenFonts;
    internal bool StrictText, CustomPaint;
    internal string? TextError { get; private set; }
    private ITextMeasurer? fonts;

    internal const string RestoreFonts = "Cannot measure UI text. Restore data/fonts.json, the referenced font files " +
        "and the x64 SDL3 and SDL3_ttf libraries.";

    internal static bool FontError(Exception e) => e is InvalidDataException or InvalidOperationException or IOException
        or UnauthorizedAccessException or ArgumentException or DllNotFoundException or BadImageFormatException
        or TypeInitializationException or EntryPointNotFoundException;

    internal void CloseFonts() => fonts?.Dispose();

    internal TextMetrics? Measure(UiElement item)
    {
        var caption = item.Label();
        var box = item.Bounds.Size;
        if (item.Measurement is { } cached && cached.BoxWidth == box.Width && cached.BoxHeight == box.Height)
            return cached;
        if (TextError != null) return null;
        if (OpenFonts == null)
        {
            TextError = "Configure Render = Offscreen.Command() to measure UI text.";
            return null;
        }
        try
        {
            fonts ??= OpenFonts();
            var result = fonts.Measure(caption, box, item.Wrap);
            item.Wrapped = null;
            return item.Measurement = result;
        }
        catch (Exception e) when (FontError(e))
        {
            TextError = RestoreFonts;
            return null;
        }
    }

    internal string Source(UiElement item) => (CustomPaint, item.Styled) switch
    {
        (true, true) => "customLayout",
        (true, false) => "customDefaults",
        (false, true) => "layout",
        _ => "defaults"
    };

    private Lettering CaptionFor(UiElement item)
    {
        if (!item.Wrap) return item.Label();
        var metrics = Measure(item);
        if (metrics == null && StrictText)
            throw new InvalidDataException($"Cannot wrap '{item.Name}'. {TextError}");
        return item.Wrapped ??= metrics == null
            ? item.Label() with { MeasurementError = TextError }
            : item.Label() with { Value = string.Join('\n', metrics.Lines) };
    }

    // Use the actual layout algorithm for off-page fields. Do not scroll, change
    // focus or add their names/commands to the materialized page.
    internal IEnumerable<UiElement> TextElements()
    {
        foreach (var element in elements)
            if (element.Visible && (element.Kind is "text" or "button" || element.Input is { Display.Length: 0 }))
                yield return element;
        var fields = new List<UiElement>();
        foreach (var list in Lists)
        {
            if (!list.Owner.Visible) continue;
            for (int i = 0; i < list.Keys.Count; i++)
            {
                if (i >= list.First && i < list.Stop) continue;
                var row = new UiRow(list, list.Keys[i]);
                row.Bind(i);
                fields.Clear();
                Place(row.Root, list.SampleSlot, true, list.Owner.Enabled, detached: fields);
                foreach (var field in fields)
                    if (field.Visible && field.Kind is "text" or "button") yield return field;
            }
        }
    }

    internal void SizeForQuery(UiElement item)
    {
        if (item.Row is not { } row || item.Visible || item.Reason == "hidden") return;
        var list = row.List;
        Place(row.Root, list.SampleSlot, list.Owner.Visible, list.Owner.Enabled, detached: []);
        item.Visible = false;
    }
}
