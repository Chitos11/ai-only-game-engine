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

    internal sealed partial class FontBook : ITextMeasurer
    {
        readonly record struct Item(Key Key, Glyph Glyph);
        readonly List<Item> line = [];
        public readonly List<TextQuad> Quads = [];

        Key SelectKey(Face? primary, Lettering text, Vector2 size, int scalar)
        {
            var face = Resolve(primary, text.Bold, scalar);
            return new Key(face, text.Bold && face is { Bold: false }, size, scalar);
        }

        Item Lookup(Face? primary, Lettering text, Vector2 size, int scalar)
        {
            var key = SelectKey(primary, text, size, scalar);
            return new Item(key, GetGlyph(key));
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

        (int Ascent, int Step) LineMetrics(Face? primary, bool bold, Vector2 size)
        {
            var metrics = primary ?? Find(fallbacks[0], bold)!;
            metrics.Select(size, bold && !metrics.Bold);
            return (TTF.GetFontAscent(metrics.Handle), TTF.GetFontLineSkip(metrics.Handle));
        }

        public TextMetrics Measure(Lettering text, Size box, bool wrap)
        {
            var primary = Find(text.Font, text.Bold);
            var size = Vector2.Clamp(new Vector2(text.Size), Vector2.One, new Vector2(1024));
            int step = primary == null && fallbacks.Count == 0 ? 0 : LineMetrics(primary, text.Bold, size).Step;
            HashSet<int>? absent = null;
            int Advance(Rune rune)
            {
                var key = SelectKey(primary, text, size, rune.Value);
                if (key.Face == null) (absent ??= []).Add(rune.Value);
                if (advances.TryGetValue(key, out int advance)) return advance;
                if (advances.Count >= 2048) advances.Clear();
                return advances[key] = GlyphAdvance(key, out _, out _);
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
            // For layout-managed labels the mask and pen both live in canvas
            // pixels. Scale the completed geometry, never re-hint the line to fit.
            var requested = (text.CanvasMetrics ? Vector2.One : scale) * text.Size;
            if (!aligned && !text.CanvasMetrics) requested = new Vector2(MathF.Round(MathF.Max(requested.X, requested.Y)));
            // Cap only the raster, never the transform or the destination size.
            var size = Vector2.Clamp(requested, Vector2.One, new Vector2(1024));
            var ratio = size / text.Size;
            bool pixelAligned = aligned && requested == size && (!text.CanvasMetrics || scale == Vector2.One);

            // Express the viewport and camera offset along the two glyph axes.
            // Snap after adding it, then remove it because Emit applies world.
            Vector2 origin = default;
            if (pixelAligned)
            {
                origin = swapped ? new(world.M32, world.M31) : world.Translation;
                if (world.M11 < 0 || world.M12 < 0) origin.X = -origin.X;
                if (world.M21 < 0 || world.M22 < 0) origin.Y = -origin.Y;
            }
            var (ascent, step) = LineMetrics(primary, text.Bold, size);
            var value = Canonical(text.Value);
            int count = 1;
            foreach (var ch in value) if (ch == '\n') count++;
            var box = command.Box;
            // DrawString centers the complete line spacing, including any external leading.
            float y = box.Y * ratio.Y + (box.Height * ratio.Y - step * (float)count) / 2 + ascent;
            foreach (var part in value.AsSpan().Split('\n'))
            {
                var row = value.AsSpan()[part].TrimEnd('\r');
                var rule = new TextWidth(size.X);
                float width = Measure(row, text, primary, size, box.Width * ratio.X, rule);
                Place(text, primary, box, width, y, ratio, rule.Spacing, origin, pixelAligned);
                y += step;
            }
        }

        float Measure(ReadOnlySpan<char> row, Lettering text, Face? primary, Vector2 size, float width, TextWidth rule)
        {
            line.Clear();
            int length = 0;
            foreach (var rune in row.EnumerateRunes())
            {
                var item = Lookup(primary, text, size, rune.Value);
                if (!text.PointAnchor && !rule.Fits(length, line.Count, item.Glyph.Advance, width))
                {
                    Truncated++;
                    item = Lookup(primary, text, size, 0x2026);
                    while (line.Count > 0 && !rule.Fits(length, line.Count, item.Glyph.Advance, width))
                    {
                        length -= line[^1].Glyph.Advance;
                        line.RemoveAt(line.Count - 1);
                    }
                    if (rule.Fits(length, line.Count, item.Glyph.Advance, width))
                    {
                        line.Add(item);
                        length += item.Glyph.Advance;
                    }
                    break;
                }
                line.Add(item);
                length += item.Glyph.Advance;
            }
            return length + Math.Max(0, line.Count - 1) * rule.Spacing;
        }

        void Place(Lettering text, Face? primary, RectangleF box, float width, float baseline, Vector2 ratio,
            float spacing, Vector2 origin, bool pixelAligned)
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
            foreach (var (key, glyph) in line)
            {
                if (key.Face == null) missing.Add(key.Code);
                else
                {
                    if (key.Face != primary) substitutions.Add(new(text.Font, key.Face.Name, key.Code));
                    if (key.Synthetic) synthetic.Add(key.Face.Name);
                }
                float pen = advance + index * spacing;
                float x = anchor + MathF.Round(start + pen);
                var src = glyph.Source;
                var dest = new RectangleF((x + glyph.Left) / ratio.X, (y - glyph.Top) / ratio.Y,
                    src.Width / ratio.X, src.Height / ratio.Y);
                Quads.Add(new(glyph.Page.Image, src, dest, pixelAligned));
                advance += glyph.Advance;
                index++;
            }
        }
    }
}
