using System.Buffers.Binary;
using System.Text.Json;
using Engine.Rendering;
using Engine.ThreeD;
using SharpGLTF.Schema2;
using StbImageSharp;

namespace Engine.Models;

internal static class ModelImages
{
    // SharpGLTF validates the signature later without the image index in its error.
    public static bool CheckFormat(Image image)
    {
        var data = image.Content.Content.Span;
        if (!data.StartsWith(PngHeader) && !IsJpeg(data))
            throw new InvalidDataException($"Image[{image.LogicalIndex}]: unsupported image. Export a PNG or JPEG.");
        return true;
    }

    private static bool IsJpeg(ReadOnlySpan<byte> data) => data.Length >= 2 && data[0] == 255 && data[1] == 216;

    // Skip length-prefixed segments (including embedded thumbnails) and byte stuffing
    // inside entropy-coded scans. Padding after the outer EOI is permitted.
    private static bool HasJpegEnd(ReadOnlySpan<byte> data)
    {
        int offset = 2;
        bool scanning = false;
        while (offset < data.Length)
        {
            if (scanning)
            {
                int marker = data[offset..].IndexOf((byte)0xff);
                if (marker < 0) return false;
                offset += marker;
            }
            if (data[offset] != 0xff) return false;
            while (offset < data.Length && data[offset] == 0xff) ++offset;
            if (offset == data.Length) return false;
            byte code = data[offset++];
            if (code == 0xd9) return true;
            if (scanning && code is 0 or >= 0xd0 and <= 0xd7) continue;
            if (data.Length - offset < 2) return false;
            int length = BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
            if (length < 2 || length > data.Length - offset) return false;
            offset += length;
            scanning = code == 0xda;
        }
        return false;
    }

    // Inspect all headers before allocating pixels for even the first image.
    public static SurfaceImage[] Decode(IReadOnlyList<Image> images, JsonElement[] sources)
    {
        var result = new SurfaceImage[images.Count];
        var encoded = new ReadOnlyMemory<byte>[images.Count];
        var jpeg = new bool[images.Count];
        long pixels = 0;
        int index = 0;
        try
        {
            for (; index < images.Count; index++)
            {
                var data = encoded[index] = images[index].Content.Content;
                var span = data.Span;
                var element = sources[index];
                string? declared = element.TryGetProperty("mimeType", out var mime) ? mime.GetString() : null;
                if (element.TryGetProperty("uri", out var uri) && uri.GetString() is string s &&
                    s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && s.IndexOf(';') is > 5 and var separator)
                    declared ??= s[5..separator];

                int width, height;
                if (span.StartsWith(PngHeader))
                {
                    if (span.Length < 24 || !span.Slice(12,4).SequenceEqual("IHDR"u8))
                        throw new InvalidDataException("Truncated PNG header.");
                    width = BinaryPrimitives.ReadInt32BigEndian(span[16..]);
                    height = BinaryPrimitives.ReadInt32BigEndian(span[20..]);
                }
                else if (IsJpeg(span))
                {
                    jpeg[index] = true;
                    if (!HasJpegEnd(span))
                        throw new InvalidDataException("Truncated JPEG. Missing end marker.");
                    using var stream = Open(data);
                    var info = ImageInfo.FromStream(stream) ?? throw new InvalidDataException("Invalid JPEG header.");
                    width = info.Width;
                    height = info.Height;
                }
                else throw new InvalidDataException("Unsupported image. Export a PNG or JPEG.");
                string kind = jpeg[index] ? "image/jpeg" : "image/png";
                if (declared != null && declared != kind)
                    throw new InvalidDataException($"Declared {declared}, found {kind}.");
                if (width is < 1 or > 8192 || height is < 1 or > 8192)
                    throw new InvalidDataException($"Image size {width} x {height}. Each side must be 1 to 8192.");
                pixels += (long)width * height;
                if (pixels > 64_000_000) throw new InvalidDataException($"Model pixels: {pixels} exceeds 64000000.");
            }

            for (index = 0; index < images.Count; index++)
            {
                using var stream = Open(encoded[index]);
                if (jpeg[index])
                {
                    var jpg = ImageResult.FromStream(stream, ColorComponents.RedGreenBlueAlpha);
                    result[index] = new(jpg.Width, jpg.Height, jpg.Data);
                }
                else
                {
                    var png = PngImage.Read(stream);
                    result[index] = new(png.Width, png.Height, png.Rgba);
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new InvalidDataException($"Image[{index}]: {e.Message} Re-export as 8-bit RGBA PNG or a complete JPEG.");
        }
        return result;
    }

    private static ReadOnlySpan<byte> PngHeader => [137, 80, 78, 71, 13, 10, 26, 10];

    private static MemoryStream Open(ReadOnlyMemory<byte> data)
    {
        if (!System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out var bytes))
            return new(data.ToArray(), writable: false);
        return new(bytes.Array!, bytes.Offset, bytes.Count, writable: false);
    }
}
