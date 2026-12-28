using System.Drawing;
using Engine.Rendering;

namespace Engine.Cli;

// Pen positions are in the same canvas units as the UI, even on a scaled display.
internal interface ITextAdvances
{
    int Advance(Lettering label, int scalar);
}

internal sealed class InputLine
{
    public readonly Lettering Label;
    private readonly float[] pen;
    public float Width => pen[^1];
    public float At(int offset) => pen[offset];

    public InputLine(Lettering label, ITextAdvances? metrics)
    {
        Label = label with { Align = Alignment.Near };
        pen = new float[label.Value.Length + 1];
        int count = 0, index = 0;
        long width = 0;
        float spacing = new TextWidth(label.Size).Spacing;
        foreach (var rune in label.Value.EnumerateRunes())
        {
            width += metrics?.Advance(label, rune.Value) ?? (int)Math.Ceiling(label.Size * .6);
            index += rune.Utf16SequenceLength;
            pen[index] = width + count++ * spacing;
        }
    }
}

public sealed partial class UiLayout
{
    private InputLine LineFor(UiElement item)
    {
        var input = item.Input!;
        var label = item.Label();
        if (input.Line is { } line && line.Label.Value == label.Value && line.Label.Size == label.Size)
            return line;
        if (fonts == null && OpenFonts != null && TextError == null)
        {
            try { fonts = OpenFonts(); }
            catch (Exception e) when (FontError(e)) { TextError = RestoreFonts; }
        }
        if (StrictText && TextError != null) throw new InvalidDataException(TextError);
        return input.Line = new(label, fonts as ITextAdvances);
    }

    private static float Start(UiElement item, InputLine line)
    {
        var input = item.Input!;
        var box = item.Bounds;
        float pad = Math.Min(box.Width / 2f, line.Label.Size / 6);
        float free = box.Width - pad * 2 - line.Width;
        float shift = free >= 0 ? item.Align switch { "end" => free, "center" => free / 2, _ => 0 } :
            input.Draft == null ? 0 : Math.Clamp(box.Width / 2f - pad - line.At(input.CaretOffset), free, 0);
        return box.X + pad + shift;
    }

    private int HitCharacter(UiElement item, float x)
    {
        var field = item.Input!;
        if (field.Count == 0) return 0;
        var line = LineFor(item);
        float local = x - Start(item, line);
        for (int i = 0; i < field.Count; i++)
            if (local < (line.At(field.Boundary(i)) + line.At(field.Boundary(i + 1))) / 2) return i;
        return field.Count;
    }

    private void DrawInput(Frame2D frame, UiElement item)
    {
        var field = item.Input!;
        var box = item.Bounds;
        bool active = Editing == item;
        bool prompt = field.Display.Length == 0;
        frame.Rectangle(box, Color.FromArgb(10, 23, 40));
        frame.Rectangle(box, item.Focused ? Color.FromArgb(255, 204, 100) : Color.SlateGray, 2);
        if (!active && item.Text.Length == 0) return;
        var line = LineFor(item);
        float start = Start(item, line);
        int height = Math.Clamp((int)Math.Ceiling(line.Label.Size * 1.2f), 1, box.Height);
        int y = box.Y + (box.Height - height) / 2;
        if (active && !field.Composing && field.Left != field.Right)
        {
            float left = line.At(field.SelectionStart);
            frame.Rectangle(new RectangleF(start + left, y, line.At(field.SelectionEnd) - left, height),
                Color.FromArgb(36, 103, 156));
        }
        if (item.Text.Length != 0)
        {
            if (prompt)
                frame.Caption(item.Label(), box, Color.LightSlateGray);
            else
            {
                // Fit the entire run and clip with the element layer. Never ellipsize a user's text.
                float pad = line.Label.Size / 6;
                frame.Caption(line.Label, new(start - pad, box.Y, line.Width + pad * 2 + 1, box.Height),
                    item.Enabled ? Color.White : Color.LightSlateGray);
            }
        }
        if (!active) return;
        if (field.Composing)
        {
            float left = line.At(field.SelectionStart);
            float right = line.At(field.SelectionStart + field.Composition.Length);
            frame.Rectangle(new RectangleF(start + left, y + height - 1, Math.Max(1, right - left), 1), Color.Cyan);
        }
        int width = Math.Min(2, box.Width);
        int x = Math.Clamp((int)MathF.Round(start + line.At(field.CaretOffset)), box.Left, box.Right - width);
        field.Caret = new Rectangle(x, y, width, height);
        frame.Rectangle(field.Caret, Color.Cyan);
    }
}
