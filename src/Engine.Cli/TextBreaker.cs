using System.Drawing;
using System.Globalization;
using System.Text;
using Engine.Rendering;

namespace Engine.Cli;

internal interface ITextMeasurer : IDisposable
{
    TextMetrics Measure(Lettering text, Size box, bool wrap);
}

internal sealed record TextMetrics(int BoxWidth, int BoxHeight, long RequiredWidth, long RequiredHeight,
    int LineHeight, string[] Lines)
{
    public string[] MissingFonts { get; init; } = [];
    public string[] MissingCodePoints { get; init; } = [];
    public int LineCount => Lines.Length;
    public long OverflowX => Math.Max(0, RequiredWidth - BoxWidth);
    public long OverflowY => Math.Max(0, RequiredHeight - BoxHeight);
    public bool Fits => OverflowX == 0 && OverflowY == 0 && MissingFonts.Length == 0 && MissingCodePoints.Length == 0;
}

// Preserve the renderer's order of floating-point operations at an exact fit.
// DrawString reserves 1/6 em for overhang on each side.
internal readonly record struct TextWidth(float Em)
{
    public float Spacing => Em / 50f;
    public bool Fits(long advance, int count, int next, float width) =>
        advance + count * Spacing + next <= width - Em / 3f;

    public long Required(long advance, int count, int last)
    {
        if (count == 0) return 0;
        double length = advance - last + (count - 1) * Spacing + last;
        long pixels = (long)Math.Ceiling(length + Em / 3f);
        if (!Fits(advance - last, count - 1, last, pixels)) return pixels + 1;
        return pixels > 0 && Fits(advance - last, count - 1, last, pixels - 1) ? pixels - 1 : pixels;
    }
}

internal static class TextBreaker
{
    private readonly record struct Cell(int Start, int Scalar, long Advance, int Count, int Last)
    {
        public bool NonBreakingSpace => Scalar is 0x00a0 or 0x202f;
        public bool Space => !NonBreakingSpace && Rune.IsWhiteSpace(new Rune(Scalar));
        public bool EastAsian => Scalar is >= 0x3040 and <= 0x30ff or >= 0x3400 and <= 0x9fff
            or >= 0xf900 and <= 0xfaff or >= 0xff66 and <= 0xff9f or >= 0x20000 and <= 0x323af;
        public bool Opens => Rune.GetUnicodeCategory(new Rune(Scalar)) is UnicodeCategory.OpenPunctuation
            or UnicodeCategory.InitialQuotePunctuation;
        public bool Closes => Rune.GetUnicodeCategory(new Rune(Scalar)) is UnicodeCategory.ClosePunctuation
            or UnicodeCategory.FinalQuotePunctuation || Scalar is '。' or '、' or '，' or '．' or '！' or '？'
            or ',' or '.' or '!' or '?' or ':' or ';' or '…' or '：' or '；';
    }

    public static TextMetrics Measure(string text, Size box, bool wrap, float em, int lineHeight, Func<Rune, int> advance)
    {
        var width = new TextWidth(em);
        var lines = new List<string>();
        long required = 0;
        if (text.AsSpan().IndexOfAnyInRange('\ud800', '\udfff') >= 0)
        {
            // Replace isolated surrogates just as the renderer's EnumerateRunes does.
            var valid = new StringBuilder(text.Length);
            foreach (var rune in text.EnumerateRunes()) valid.Append(rune);
            text = valid.ToString();
        }
        foreach (string raw in text.Split('\n'))
        {
            string value = raw.TrimEnd('\r');
            if (!wrap)
            {
                long length = 0;
                int count = 0, last = 0;
                foreach (var rune in value.EnumerateRunes())
                {
                    last = advance(rune);
                    length += last;
                    count++;
                }
                required = Math.Max(required, width.Required(length, count, last));
                lines.Add(value);
                continue;
            }

            // Prefix sums at grapheme boundaries. Searching back to the last legal
            // word break never needs another glyph lookup or substring measurement.
            var cells = new List<Cell>();
            long sum = 0;
            int scalars = 0;
            for (int i = 0; i < value.Length;)
            {
                int length = StringInfo.GetNextTextElementLength(value.AsSpan(i));
                int last = 0;
                foreach (var rune in value.AsSpan(i, length).EnumerateRunes())
                {
                    last = advance(rune);
                    sum += last;
                    scalars++;
                }
                cells.Add(new(i, Rune.GetRuneAt(value, i).Value, sum, scalars, last));
                i += length;
            }

            int countBefore = lines.Count;
            int first = 0;
            while (first < cells.Count)
            {
                if (cells[first].Space) { first++; continue; }
                Cell before = first == 0 ? default : cells[first - 1];
                int preferred = -1, legal = -1;
                for (int i = first; i < cells.Count; i++)
                {
                    var cell = cells[i];
                    if (cell.Space) continue;
                    bool fits = width.Fits(cell.Advance - before.Advance - cell.Last,
                        cell.Count - before.Count - 1, cell.Last, box.Width);
                    if (!fits && legal >= first) break;
                    int next = i + 1;
                    while (next < cells.Count && cells[next].Space) next++;
                    if (next == cells.Count) { preferred = i; break; }
                    if (cell.Opens || cells[next].Closes || cell.NonBreakingSpace || cells[next].NonBreakingSpace)
                        continue;
                    legal = i;
                    if (next != i + 1 || cell.EastAsian || cells[next].EastAsian) preferred = i;
                    // A too-wide cluster (including any attached punctuation) must
                    // still consume input. Keep its real width for the diagnostic.
                    if (!fits) break;
                }
                int end = preferred >= first ? preferred : legal;
                var tail = cells[end];
                required = Math.Max(required, width.Required(tail.Advance - before.Advance,
                    tail.Count - before.Count, tail.Last));
                int stop = end + 1 == cells.Count ? value.Length : cells[end + 1].Start;
                lines.Add(value[cells[first].Start..stop]);
                first = end + 1;
            }
            if (lines.Count == countBefore) lines.Add("");
        }
        return new(box.Width, box.Height, required, text.Length == 0 ? 0 : (long)lineHeight * lines.Count,
            lineHeight, lines.ToArray());
    }
}
