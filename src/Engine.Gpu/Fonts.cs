using System.Numerics;
using SDL3;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>A Unicode scalar drawn using an explicitly registered fallback.</summary>
public readonly record struct FontFallback(string Requested, string Font, int CodePoint);

public sealed partial class FrameDevice
{
    /// <summary>Copy one face into device memory. Register normal and bold files separately under the same name.</summary>
    public void RegisterFont(string name, ReadOnlySpan<byte> bytes, bool bold = false)
    {
        CheckOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        fonts.Register(name, new FontData(bytes), bold);
    }

    internal FontBook Fonts
    {
        get { CheckOwner(); return fonts; }
    }

    // Family aliases share pinned bytes, but each face needs its own stream position, size and style.
    internal sealed class FontData
    {
        readonly byte[] bytes;

        public FontData(ReadOnlySpan<byte> source)
        {
            bytes = GC.AllocateUninitializedArray<byte>(source.Length, pinned: true);
            source.CopyTo(bytes);
        }

        public FontData(string file)
        {
            using var input = File.OpenRead(file);
            if (input.Length > Array.MaxLength) throw new IOException("Font file too large.");
            bytes = GC.AllocateUninitializedArray<byte>((int)input.Length, pinned: true);
            input.ReadExactly(bytes);
        }

        public unsafe nint Open()
        {
            if (bytes.Length == 0) throw new ArgumentException("Font data is empty.", nameof(bytes));
            fixed (byte* p = bytes) return Need(IOFromConstMem((nint)p, (nuint)bytes.Length));
        }
    }

    /// <summary>Try this registered family after the requested font, in order of registration.</summary>
    public void AddFallbackFont(string name)
    {
        CheckOwner();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        fonts.AddFallback(name);
    }

    // SDL_ttf reads on demand. Keep both the stream and its pinned storage alive through CloseFont.
    internal sealed class Face : IDisposable
    {
        readonly FontData buffer;
        readonly nint stream;
        int rasterized;
        public readonly string Name;
        public readonly bool Bold;
        public readonly nint Handle;

        public Face(string name, FontData data, bool bold)
        {
            Name = name;
            Bold = bold;
            buffer = data;
            stream = data.Open();
            try
            {
                Handle = TTF.OpenFontIO(stream, false, 16);
                if (Handle == 0)
                    throw new ArgumentException($"Cannot open font '{name}': {GetError()}", nameof(data));
            }
            catch { CloseIO(stream); throw; }
        }

        public void Select(Vector2 size, bool synthetic)
        {
            // Changing size flushes SDL_ttf's own raster cache, independent of the GPU pages.
            if (rasterized >= 256)
            {
                Check(TTF.SetFontSizeDPI(Handle, size.X == 1 ? 2 : 1, 72, 72));
                rasterized = 0;
            }
            // SetFontSize retains the previous DPI. Always reset both axes when
            // switching from a stretched label to a regular one. FreeType uses
            // 1/64 pixel units, so 72/64 pt at (64*x, 64*y) DPI gives an x by y em.
            if (size.X == size.Y)
                Check(TTF.SetFontSizeDPI(Handle, size.Y, 72, 72));
            else
                Check(TTF.SetFontSizeDPI(Handle, 72f / 64, (int)MathF.Round(size.X * 64), (int)MathF.Round(size.Y * 64)));
            TTF.SetFontStyle(Handle, synthetic ? TTF.FontStyleFlags.Bold : TTF.FontStyleFlags.Normal);
        }

        public void Rasterized() => rasterized++;

        public void Dispose()
        {
            TTF.CloseFont(Handle);
            CloseIO(stream);
            GC.KeepAlive(buffer);
        }
    }

    internal sealed partial class FontBook
    {
        readonly Dictionary<(string Name, bool Bold), Face> faces = [];
        readonly List<string> fallbacks = [];
        readonly HashSet<string> unknown = [], synthetic = [];
        readonly HashSet<FontFallback> substitutions = [];
        readonly HashSet<int> missing = [];
        bool initialized;

        public bool HasFonts => faces.Count > 0;
        public int Skipped { get; private set; }
        public int Truncated { get; private set; }

        public void Register(string name, FontData data, bool bold)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            if (faces.ContainsKey((name, bold))) throw new ArgumentException($"Font '{name}' is already registered for this weight.");
            if (!initialized)
            {
                // Load the shipped SDL3 by its unversioned name before SDL_ttf
                // resolves libSDL3.so.0. GetVersion starts no video subsystem.
                _ = GetVersion();
                if (!TTF.Init()) throw new InvalidOperationException($"SDL_ttf: {GetError()}");
                initialized = true;
            }
            var face = new Face(name, data, bold);
            try { faces.Add((name, bold), face); }
            catch { face.Dispose(); throw; }
        }

        public void AddFallback(string name)
        {
            if (Find(name, false) == null) throw new ArgumentException($"Font '{name}' is not registered.", nameof(name));
            if (fallbacks.Contains(name)) throw new ArgumentException($"Font '{name}' is already a fallback.", nameof(name));
            fallbacks.Add(name);
        }

        Face? Find(string name, bool bold) =>
            faces.GetValueOrDefault((name, bold)) ?? faces.GetValueOrDefault((name, !bold));

        Face? Resolve(Face? primary, bool bold, int scalar)
        {
            if (primary != null && TTF.FontHasGlyph(primary.Handle, (uint)scalar)) return primary;
            foreach (string name in fallbacks)
            {
                var face = Find(name, bold)!;
                if (face != primary && TTF.FontHasGlyph(face.Handle, (uint)scalar)) return face;
            }
            return null;
        }

        public void Begin()
        {
            Skipped = Truncated = 0;
            unknown.Clear();
            synthetic.Clear();
            substitutions.Clear();
            missing.Clear();
            foreach (var page in pages) page.Pinned = false;
        }

        public FramePixels Result(int w, int h, byte[] rgba, int calls) => new(w, h, rgba, Skipped, calls)
        {
            TruncatedLines = Truncated,
            MissingFonts = unknown.ToArray(),
            MissingCodePoints = missing.ToArray(),
            Fallbacks = substitutions.ToArray(),
            SyntheticBoldFonts = synthetic.ToArray()
        };

        public void Dispose()
        {
            foreach (var page in pages) page.Dispose();
            pages.Clear();
            cache.Clear();
            foreach (var face in faces.Values) face.Dispose();
            faces.Clear();
            if (initialized) TTF.Quit();
        }
    }
}
