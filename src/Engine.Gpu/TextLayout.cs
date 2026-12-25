using System.Drawing;
using System.Numerics;
using System.Text;
using Engine.Rendering;
using SDL3;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    internal readonly record struct TextQuad(Texture Image, Rectangle Source, RectangleF Box);

    internal sealed partial class FontBook
    {
        readonly record struct Item(Key Key, Glyph Glyph);
        readonly List<Item> line = [];
        public readonly List<TextQuad> Quads = [];

        Item Lookup(Face? primary, Lettering text, int size, int scalar)
        {
            var face = Resolve(primary, text.Bold, scalar);
            var key = new Key(face, text.Bold && face is { Bold: false }, size, scalar);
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

            // Rasterize at the larger transformed axis, then map the mask back to local units.
            float scale = MathF.Max(new Vector2(world.M11, world.M12).Length(),
                                    new Vector2(world.M21, world.M22).Length());
            float em = MathF.Round(text.Size * scale);
            if (!float.IsFinite(em) || em > 1024) throw new ArgumentOutOfRangeException(nameof(text), "Font exceeds 1024 output pixels.");
            int size = Math.Max(1, (int)em);
            float ratio = size / text.Size;
            var metrics = primary ?? Find(fallbacks[0], text.Bold)!;
            metrics.Select(size, text.Bold && !metrics.Bold);
            int ascent = TTF.GetFontAscent(metrics.Handle);
            int step = TTF.GetFontLineSkip(metrics.Handle);
            var value = Canonical(text.Value);
            int count = 1;
            foreach (var ch in value) if (ch == '\n') count++;
            var box = command.Box;
            // DrawString centers the complete line spacing, including any external leading.
            float y = box.Y * ratio + (box.Height * ratio - step * (float)count) / 2 + ascent;
            foreach (var part in value.AsSpan().Split('\n'))
            {
                var row = value.AsSpan()[part].TrimEnd('\r');
                // At 30 px the grid-fitted GDI+ reference advances 18.6 px for a Mono
                // cell whose hinted FreeType advance is 18. Keep spacing fractional.
                float spacing = size / 50f;
                float width = Measure(row, text, primary, size, box.Width * ratio, spacing);
                Place(text, primary, box, width, y, ratio, spacing);
                y += step;
            }
        }

        float Measure(ReadOnlySpan<char> row, Lettering text, Face? primary, int size, float width, float spacing)
        {
            line.Clear();
            int length = 0;
            float available = width - size / 3f; // DrawString reserves 1/6 em for overhang on each side.
            foreach (var rune in row.EnumerateRunes())
            {
                var item = Lookup(primary, text, size, rune.Value);
                if (!text.PointAnchor && length + line.Count * spacing + item.Glyph.Advance > available)
                {
                    Truncated++;
                    item = Lookup(primary, text, size, 0x2026);
                    while (line.Count > 0 && length + line.Count * spacing + item.Glyph.Advance > available)
                    {
                        length -= line[^1].Glyph.Advance;
                        line.RemoveAt(line.Count - 1);
                    }
                    if (length + line.Count * spacing + item.Glyph.Advance <= available)
                    {
                        line.Add(item);
                        length += item.Glyph.Advance;
                    }
                    break;
                }
                line.Add(item);
                length += item.Glyph.Advance;
            }
            return length + Math.Max(0, line.Count - 1) * spacing;
        }

        void Place(Lettering text, Face? primary, RectangleF box, float width, float baseline, float ratio, float spacing)
        {
            float center = (box.X + box.Width / 2) * ratio;
            float half = text.PointAnchor ? 0 : box.Width * ratio / 2;
            float padding = text.Size * ratio / 6;
            float start = text.Align switch
            {
                Alignment.Near => center - half + padding,
                Alignment.Far => center + half - padding - width,
                _ => center - width / 2f
            };
            float y = MathF.Floor(baseline);
            int advance = 0, index = 0;
            foreach (var (key, glyph) in line)
            {
                if (key.Face == null) missing.Add(key.Code);
                else
                {
                    if (key.Face != primary) substitutions.Add(new(text.Font, key.Face.Name, key.Code));
                    if (key.Synthetic) synthetic.Add(key.Face.Name);
                }
                float x = MathF.Round(start + advance + index * spacing);
                var src = glyph.Source;
                var dest = new RectangleF((x + glyph.Left) / ratio, (y - glyph.Top) / ratio,
                    src.Width / ratio, src.Height / ratio);
                Quads.Add(new(glyph.Page.Image, src, dest));
                advance += glyph.Advance;
                index++;
            }
        }
    }
}
