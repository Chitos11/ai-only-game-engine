using System.Drawing;
using System.Numerics;
using System.Text;
using Engine.Cli;
using Engine.Rendering;
using SDL3;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    internal readonly record struct TextQuad(Texture Image, Rectangle Source, RectangleF Box, bool PixelAligned);

    internal sealed partial class FontBook : ITextMeasurer, IGlyphCoverage, ITextAdvances
    {
        public IEnumerable<string> MissingGlyphs(string text, UiFace[] styles, bool requireAll)
        {
            bool Covered(int scalar)
            {
                foreach (var (name, bold) in styles)
                {
                    bool found = Resolve(Find(name, bold), bold, scalar) != null;
                    if (requireAll && !found) return false;
                    if (!requireAll && found) return true;
                }
                return requireAll;
            }

            if (faces.Count == 0) throw new InvalidDataException("No fonts registered.");
            foreach (var rune in Canonical(text).EnumerateRunes())
                if (rune.Value is not ('\r' or '\n') && !Covered(rune.Value)) yield return $"U+{rune.Value:X4}";
        }

        readonly record struct Item(Key Key, Glyph Glyph, int Advance);
        readonly List<Item> line = [];
        public readonly List<TextQuad> Quads = [];

        Key SelectKey(Face? primary, Lettering text, Vector2 size, int scalar)
        {
            var face = Resolve(primary, text.Bold, scalar);
            return new Key(face, text.Bold && face is { Bold: false }, size, scalar);
        }

        Item Lookup(Face? primary, Lettering text, Vector2 raster, Vector2 metrics, int scalar)
        {
            var key = SelectKey(primary, text, raster, scalar);
            var glyph = GetGlyph(key);
            int advance = raster == metrics ? glyph.Advance : CachedAdvance(key with { Size = metrics });
            return new Item(key, glyph, advance);
        }

        // Composing jamo before fallback selection lets a font supply the complete syllable.
        // Keep the normalized form only for the lifetime of the caller's original string.
        readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, string> composed = new();

        string Canonical(string value)
        {
            bool jamo = false;
            foreach (char c in value)
                if (c is >= '\u1100' and <= '\u11ff') { jamo = true; break; }
            if (!jamo) return value;
            return composed.GetValue(value, static s =>
            {
                try { return s.Normalize(); }
                catch (ArgumentException) { return s; } // EnumerateRunes replaces malformed UTF-16.
            });
        }

        // A metrics-only book has the same faces and hinting, but never allocates
        // a GPU texture or calls GetGlyphImage. Bound even a changing alphabet.
        readonly Dictionary<Key, int> advances = [];

        static Vector2 CanvasSize(Lettering text) => new(Math.Clamp(text.Size, 1, 1024));

        int CachedAdvance(Key key)
        {
            if (advances.TryGetValue(key, out int advance)) return advance;
            if (advances.Count >= 2048) advances.Clear();
            return advances[key] = GlyphAdvance(key, out _, out _);
        }

        (int Ascent, int Step) LineMetrics(Face? primary, bool bold, Vector2 size)
        {
            var metrics = primary ?? Find(fallbacks[0], bold)!;
            metrics.Select(size, bold && !metrics.Bold);
            return (TTF.GetFontAscent(metrics.Handle), TTF.GetFontLineSkip(metrics.Handle));
        }

        public int Advance(Lettering label, int scalar) =>
            CachedAdvance(SelectKey(Find(label.Font, label.Bold), label, CanvasSize(label), scalar));

        public TextMetrics Measure(Lettering text, Size box, bool wrap)
        {
            var primary = Find(text.Font, text.Bold);
            var size = CanvasSize(text);
            int step = primary == null && fallbacks.Count == 0 ? 0 : LineMetrics(primary, text.Bold, size).Step;
            HashSet<int>? absent = null;
            int Advance(Rune rune)
            {
                var key = SelectKey(primary, text, size, rune.Value);
                if (key.Face == null) (absent ??= []).Add(rune.Value);
                return CachedAdvance(key);
            }
            var result = TextBreaker.Measure(Canonical(text.Value), box, wrap, size.X, step, Advance);
            if (primary != null && absent == null) return result;
            return result with
            {
                MissingFonts = primary == null ? [text.Font] : [],
                MissingCodePoints = absent?.Select(c => $"U+{c:X4}").ToArray() ?? []
            };
        }

        public void Layout(DrawCommand command, Matrix3x2 world)
        {
            Quads.Clear();
            var text = command.Text!;
            var primary = Find(text.Font, text.Bold);
            if (primary == null) unknown.Add(text.Font);
            if (primary == null && fallbacks.Count == 0)
            {
                Skipped++;
                foreach (var rune in text.Value.EnumerateRunes())
                    if (rune.Value is not ('\r' or '\n')) missing.Add(rune.Value);
                return;
            }
            if (text.Value.Length == 0 || command.IsEmpty()) return;

            // Axis-aligned text can map one mask texel to one output pixel, even
            // under reflection or quarter turns. Keep filtered masks for oblique text.
            bool swapped = world.M11 == 0 && world.M22 == 0;
            bool aligned = swapped || (world.M12 == 0 && world.M21 == 0);
            var scale = new Vector2(new Vector2(world.M11, world.M12).Length(),
                                    new Vector2(world.M21, world.M22).Length());
            var requested = scale * text.Size;
            if (!aligned) requested = new Vector2(MathF.Round(MathF.Max(requested.X, requested.Y)));
            // Cap only the raster, never the transform or the destination size.
            var size = Vector2.Clamp(requested, Vector2.One, new Vector2(1024));
            var ratio = size / text.Size;
            bool pixelAligned = aligned && requested == size;

            // Express the viewport and camera offset along the two glyph axes.
            // Snap after adding it, then remove it because Emit applies world.
            Vector2 origin = default;
            if (pixelAligned)
            {
                origin = swapped ? new(world.M32, world.M31) : world.Translation;
                if (world.M11 < 0 || world.M12 < 0) origin.X = -origin.X;
                if (world.M21 < 0 || world.M22 < 0) origin.Y = -origin.Y;
            }
            // Keep line breaks and baselines in canvas units for styled UI.
            // Only the masks and the final pixel snapping depend on the output.
            var metrics = text.CanvasMetrics ? CanvasSize(text) : size;
            var (ascent, step) = LineMetrics(primary, text.Bold, metrics);
            var value = Canonical(text.Value);
            int count = 1;
            foreach (var ch in value) if (ch == '\n') count++;
            var box = command.Box;
            // DrawString centers the complete line spacing, including any external leading.
            float units = text.CanvasMetrics ? 1 : ratio.Y;
            float y = box.Y * units + (box.Height * units - step * (float)count) / 2 + ascent;
            foreach (var part in value.AsSpan().Split('\n'))
            {
                var row = value.AsSpan()[part].TrimEnd('\r');
                var (width, spacing, stretch) = Measure(row, text, primary, size, box.Width,
                    text.CanvasMetrics, command.UiLabel && !text.CanvasMetrics);
                Place(text, primary, box, width, y * (text.CanvasMetrics ? ratio.Y : 1),
                    ratio, spacing, stretch, origin, pixelAligned);
                y += step;
            }
        }

        bool FitsCanvas(ReadOnlySpan<char> row, Lettering text, Face? primary, float width)
        {
            var size = CanvasSize(text);
            var rule = new TextWidth(size.X);
            long length = 0;
            int count = 0;
            foreach (var rune in row.EnumerateRunes())
            {
                int advance = CachedAdvance(SelectKey(primary, text, size, rune.Value));
                if (!rule.Fits(length, count, advance, width)) return false;
                length += advance;
                count++;
            }
            return true;
        }

        (float Width, float Spacing, float Stretch) Measure(ReadOnlySpan<char> row, Lettering text,
            Face? primary, Vector2 raster, float boxWidth, bool canvas, bool retry)
        {
            var metrics = canvas ? CanvasSize(text) : raster;
            var rule = new TextWidth(metrics.X);
            float width = canvas ? boxWidth : boxWidth * (raster.X / text.Size);
            line.Clear();
            int length = 0;
            foreach (var rune in row.EnumerateRunes())
            {
                var item = Lookup(primary, text, raster, metrics, rune.Value);
                if (!text.PointAnchor && !rule.Fits(length, line.Count, item.Advance, width))
                {
                    // Default UI keeps its original output-size placement unless
                    // hinting alone would turn a fitting line into an ellipsis.
                    if (retry && raster != CanvasSize(text) && FitsCanvas(row, text, primary, boxWidth))
                        return Measure(row, text, primary, raster, boxWidth, canvas: true, retry: false);

                    Truncated++;
                    item = Lookup(primary, text, raster, metrics, 0x2026);
                    while (line.Count > 0 && !rule.Fits(length, line.Count, item.Advance, width))
                    {
                        length -= line[^1].Advance;
                        line.RemoveAt(line.Count - 1);
                    }
                    if (rule.Fits(length, line.Count, item.Advance, width))
                    {
                        line.Add(item);
                        length += item.Advance;
                    }
                    break;
                }
                line.Add(item);
                length += item.Advance;
            }
            float stretch = canvas ? raster.X / text.Size : 1;
            float span = length + Math.Max(0, line.Count - 1) * rule.Spacing;
            return (span * stretch, rule.Spacing, stretch);
        }

        void Place(Lettering text, Face? primary, RectangleF box, float width, float baseline, Vector2 ratio,
            float spacing, float stretch, Vector2 origin, bool pixelAligned)
        {
            float center = (box.X + box.Width / 2) * ratio.X;
            float half = text.PointAnchor ? 0 : box.Width * ratio.X / 2;
            float padding = text.Size * ratio.X / 6;
            // Snap the shared anchor first. Snapping the start of each line
            // independently makes lines of different widths jump at different times.
            float anchor = pixelAligned ? MathF.Round(center + origin.X) - origin.X : 0;
            float start = text.Align switch
            {
                Alignment.Near => -half + padding,
                Alignment.Far => half - padding - width,
                _ => -width / 2f
            };
            if (!pixelAligned) start += center;
            float y = MathF.Floor(baseline + origin.Y) - origin.Y;
            int advance = 0, index = 0;
            foreach (var (key, glyph, step) in line)
            {
                if (key.Face == null) missing.Add(key.Code);
                else
                {
                    if (key.Face != primary) substitutions.Add(new(text.Font, key.Face.Name, key.Code));
                    if (key.Synthetic) synthetic.Add(key.Face.Name);
                }
                float pen = (advance + index * spacing) * stretch;
                float x = anchor + MathF.Round(start + pen);
                var src = glyph.Source;
                var dest = new RectangleF((x + glyph.Left) / ratio.X, (y - glyph.Top) / ratio.Y,
                    src.Width / ratio.X, src.Height / ratio.Y);
                Quads.Add(new(glyph.Page.Image, src, dest, pixelAligned));
                advance += step;
                index++;
            }
        }
    }
}
