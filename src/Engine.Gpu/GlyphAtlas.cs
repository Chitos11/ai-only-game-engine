using System.Drawing;
using System.Numerics;
using SDL3;
using static SDL3.SDL;

namespace Engine.Gpu;

public sealed partial class FrameDevice
{
    internal (int Pages, int Glyphs, int Evictions) FontCache => fonts.Stats;

    internal sealed partial class FontBook(FrameDevice? owner)
    {
        const int Side = 512, PageLimit = 4, GlyphsPerPage = 512;
        readonly record struct Key(Face? Face, bool Synthetic, Vector2 Size, int Code);
        readonly record struct Glyph(Page Page, Rectangle Source, int Left, int Top, int Advance);
        readonly Dictionary<Key, Glyph> cache = [];
        readonly List<Page> pages = [];
        int evictions;
        public (int, int, int) Stats => (pages.Count, cache.Count, evictions);

        // Pages are ordered least to most recently used. A batch can reference a page until
        // readback completes, including when a single frame exceeds the retention budget.
        sealed class Page(FrameDevice device, int side)
        {
            readonly byte[] rgba = new byte[side * side * 4];
            public readonly Texture Image = device.CreateTexture(side, side, GPUTextureUsageFlags.Sampler);
            public readonly List<Key> Keys = [];
            public bool Pinned;
            int x, y, row;
            bool dirty;

            public bool Fits(int w, int h) => Keys.Count < GlyphsPerPage && w <= side &&
                (x + w <= side ? y : y + row) + h <= side;

            // One transparent texel around each mask keeps rotated edges distinct.
            public unsafe Rectangle Put(Key key, int w, int h, Surface* bitmap)
            {
                if (x + w + 2 > side) { y += row; row = 0; x = 0; }
                var rect = new Rectangle(x, y, w + 2, h + 2);
                for (int j = 0; j < h; j++)
                {
                    uint* line = bitmap == null ? null : (uint*)((byte*)bitmap->Pixels + j * bitmap->Pitch);
                    for (int i = 0; i < w; i++)
                    {
                        int at = 4 * ((y + j + 1) * side + x + i + 1);
                        rgba[at] = rgba[at + 1] = rgba[at + 2] = 255;
                        rgba[at + 3] = line != null ? (byte)(line[i] >> 24) :
                            (byte)(i == 0 || i == w - 1 || j == 0 || j == h - 1 ? 255 : 0);
                    }
                }
                x += rect.Width;
                row = Math.Max(row, rect.Height);
                Keys.Add(key);
                dirty = true;
                return rect;
            }

            public void Upload()
            {
                if (!dirty) return;
                device.WriteTexture(Image, rgba);
                dirty = false;
            }

            public void Dispose() => ReleaseGPUTexture(device.device, Image.Handle);
        }

        void Touch(Page page)
        {
            page.Pinned = true;
            if (pages[^1] == page) return;
            pages.Remove(page);
            pages.Add(page);
        }

        void Evict(int index)
        {
            var page = pages[index];
            foreach (var key in page.Keys) cache.Remove(key);
            page.Dispose();
            pages.RemoveAt(index);
            evictions++;
        }

        public void Trim()
        {
            line.Clear();
            Quads.Clear();
            for (int i = pages.Count - 1; i >= 0; --i)
                if (pages[i].Image.Width > Side) Evict(i);
            while (pages.Count > PageLimit) Evict(0);
        }

        public void UploadChanges()
        {
            foreach (var page in pages) page.Upload();
        }

        static int Dimension(float size) => Math.Max(4, (int)(size * .65f));

        static int GlyphAdvance(Key key, out int left, out int top)
        {
            if (key.Face is not { } face)
            {
                left = 0;
                top = Dimension(key.Size.Y);
                return Dimension(key.Size.X) + 2;
            }
            face.Select(key.Size, key.Synthetic);
            Check(TTF.GetGlyphMetrics(face.Handle, (uint)key.Code, out left, out _, out _, out top, out int advance));
            return advance;
        }

        unsafe Glyph GetGlyph(Key key)
        {
            // All missing scalars can share one hollow square at each size.
            if (key.Face == null) key = key with { Code = 0 };
            if (cache.TryGetValue(key, out var cached))
            {
                Touch(cached.Page);
                return cached;
            }

            int advance = GlyphAdvance(key, out int left, out int top);
            int w = advance - 2, h = top;
            nint bitmap = 0;
            try
            {
                if (key.Face is { } face)
                {
                    bitmap = Need(TTF.GetGlyphImage(face.Handle, (uint)key.Code, out TTF.ImageType _));
                    face.Rasterized();
                    var surface = (Surface*)bitmap;
                    if (surface->Format != PixelFormat.ARGB8888)
                        throw new InvalidOperationException("Unexpected SDL_ttf glyph format.");
                    w = surface->Width;
                    h = surface->Height;
                }
                if (w > 2046 || h > 2046) throw new InvalidOperationException("Glyph exceeds 2046 pixels.");
                Page? page = null;
                for (int i = pages.Count - 1; i >= 0; --i)
                    if (pages[i].Fits(w + 2, h + 2)) { page = pages[i]; break; }
                if (page == null)
                {
                    if (pages.Count >= PageLimit && !pages[0].Pinned) Evict(0);
                    page = new Page(owner ?? throw new InvalidOperationException("Rasterization needs a device."),
                        Math.Max(Side, Math.Max(w, h) + 2));
                    pages.Add(page);
                }
                Touch(page);
                var source = page.Put(key, w, h, (Surface*)bitmap);
                var glyph = new Glyph(page, source, left - 1, top + 1, advance);
                cache.Add(key, glyph);
                return glyph;
            }
            finally { if (bitmap != 0) DestroySurface(bitmap); }
        }
    }
}
