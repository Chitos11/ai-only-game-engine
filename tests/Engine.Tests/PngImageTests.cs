using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Engine.Rendering;

namespace Engine.Tests;

// A fixture encoder independent of Engine.Gpu and its output-only PNG writer.
internal static class PngFixture
{
    internal static byte[] Chunk(string kind, byte[] bytes)
    {
        var chunk = new byte[bytes.Length + 12];
        BinaryPrimitives.WriteInt32BigEndian(chunk, bytes.Length);
        Encoding.ASCII.GetBytes(kind, chunk.AsSpan(4));
        bytes.CopyTo(chunk, 8);
        uint crc = uint.MaxValue;
        foreach (byte b in chunk.AsSpan(4, bytes.Length + 4))
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++) crc = crc % 2 == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320;
        }
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(bytes.Length + 8), ~crc);
        return chunk;
    }

    internal static byte[] Header(int w = 1, int h = 1, byte color = 6, byte depth = 8, byte interlace = 0)
    {
        byte[] header = [0,0,0,0, 0,0,0,0, depth,color,0,0,interlace];
        BinaryPrimitives.WriteInt32BigEndian(header, w);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), h);
        return [137, 80, 78, 71, 13, 10, 26, 10, .. Chunk("IHDR", header)];
    }

    internal static byte[] Compress(byte[] rows)
    {
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.Fastest, true)) z.Write(rows);
        return buffer.ToArray();
    }

    internal static byte[] Image(byte[]? head = null, byte[]? rows = null, byte[]? extra = null)
    {
        var z = Compress(rows ?? [0, 11, 22, 33, 44]);
        return [.. head ?? Header(), .. extra ?? [], .. Chunk("IDAT", z[..1]), .. Chunk("IDAT", []),
                .. Chunk("IDAT", z[1..]), .. Chunk("IEND", [])];
    }
}

public sealed class PngImageTests
{
    private static PngImage Read(byte[] file) => PngImage.Read(new MemoryStream(file, writable: false));
    private static InvalidDataException Bad(byte[] file) => Assert.Throws<InvalidDataException>(() => Read(file));

    [Theory]
    [InlineData(0, 8, 1)]
    [InlineData(2, 8, 3)]
    [InlineData(4, 8, 2)]
    [InlineData(6, 8, 4)]
    [InlineData(3, 1, 1)]
    [InlineData(3, 2, 1)]
    [InlineData(3, 4, 1)]
    [InlineData(3, 8, 1)]
    public void AllFiltersWithSplitDataAndStraightAlpha(byte color, byte depth, int stride)
    {
        const int width = 11, height = 5;
        int count = color == 3 ? Math.Min(1 << depth, 13) : 0;
        var palette = Enumerable.Range(0, 3 * count).Select(i => (byte)(i * 23)).ToArray();
        byte[] extra = color switch
        {
            0 => PngFixture.Chunk("tRNS", [0, 9]),
            2 => PngFixture.Chunk("tRNS", [0, 9, 0, 72, 0, 135]),
            3 => [.. PngFixture.Chunk("PLTE", palette), .. PngFixture.Chunk("tRNS", [0, 123])],
            _ => []
        };
        List<byte> scanlines = [], expected = [];
        var previous = new byte[(width * depth * stride + 7) / 8];
        for (int y = 0; y < height; y++)
        {
            var raw = new byte[previous.Length];
            for (int x = 0; x < width; x++)
            {
                if (color == 3)
                {
                    int index = (x + 3 * y) % count;
                    raw[x * depth / 8] |= (byte)(index << (8 - depth - x * depth % 8));
                    expected.AddRange(palette.AsSpan(index * 3, 3));
                    expected.Add(index switch { 0 => 0, 1 => 123, _ => 255 });
                }
                else
                {
                    byte first = (byte)(9 + x * 53 + y * 101);
                    for (int i = 0; i < stride; i++) raw[x * stride + i] = (byte)(first + i * 63);
                    byte alpha = color is 4 or 6 ? raw[(x + 1) * stride - 1] : (byte)(first == 9 ? 0 : 255);
                    expected.AddRange([first, color is 0 or 4 ? first : (byte)(first + 63),
                        color is 0 or 4 ? first : (byte)(first + 126), alpha]);
                }
            }
            scanlines.Add((byte)y);
            for (int i = 0; i < raw.Length; i++)
            {
                int a = i < stride ? 0 : raw[i - stride], b = previous[i], c = i < stride ? 0 : previous[i - stride];
                int predictor = y switch
                {
                    0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2,
                    _ => new[] { a, b, c }.MinBy(n => Math.Abs(a + b - c - n))
                };
                scanlines.Add((byte)(raw[i] - predictor));
            }
            previous = raw;
        }

        var image = Read(PngFixture.Image(PngFixture.Header(width, height, color, depth), [.. scanlines], extra));
        Assert.Equal((width, height), (image.Width, image.Height));
        Assert.Equal(expected.ToArray(), image.Rgba.ToArray());
    }

    [Fact]
    public void UnsupportedFormatsExplainHowToExport()
    {
        foreach (var header in new[] { PngFixture.Header(depth: 16), PngFixture.Header(color: 0, depth: 2),
            PngFixture.Header(interlace: 1), PngFixture.Header(color: 0, depth: 1), PngFixture.Header(color: 0, depth: 4) })
            Assert.Contains("8-bit", Bad(PngFixture.Image(header)).Message);
        foreach (string type in new[] { "acTL", "fcTL", "fdAT" })
            Assert.Contains("8-bit", Bad(PngFixture.Image(extra: PngFixture.Chunk(type, new byte[8]))).Message);
    }

    [Fact]
    public void RequiresCompleteOrderedChunksAndExactZlibStream()
    {
        var ok = PngFixture.Image();
        for (int i = 0; i < ok.Length; i++) Bad(ok[..i]);
        Bad([.. ok, 0]);
        Bad(PngFixture.Image(rows: [0, 1, 2, 3]));
        Bad(PngFixture.Image(rows: [0, 1, 2, 3, 4, 5]));
        Bad(PngFixture.Image(rows: [5, 1, 2, 3, 4]));
        Bad(PngFixture.Image(extra: PngFixture.Header()[8..]));
        Bad(PngFixture.Image(extra: PngFixture.Chunk("ABCD", [])));
        Bad(PngFixture.Image(extra: PngFixture.Chunk("tRNS", [1, 2])));
        Bad(PngFixture.Image(PngFixture.Header(color: 3), [0, 0]));
        Bad(PngFixture.Image(PngFixture.Header(color: 3), [0, 1], PngFixture.Chunk("PLTE", [0, 0, 0])));
        Bad(PngFixture.Image(PngFixture.Header(color: 3), [0, 0],
            [.. PngFixture.Chunk("tRNS", [0]), .. PngFixture.Chunk("PLTE", [0, 0, 0])]));
        var z = PngFixture.Compress([0, 1, 2, 3, 4]);
        var end = PngFixture.Chunk("IEND", []);
        Bad([.. PngFixture.Header(), .. PngFixture.Chunk("IDAT", z[..^1]), .. end]);
        Bad([.. PngFixture.Header(), .. PngFixture.Chunk("IDAT", z), .. PngFixture.Chunk("PLTE", [1, 2, 3]), .. end]);
        Bad([.. PngFixture.Header(), .. PngFixture.Chunk("IDAT", z[..3]), .. PngFixture.Chunk("tEXt", [1, 0]),
            .. PngFixture.Chunk("IDAT", z[3..]), .. end]);
        z[^1] ^= 1;
        Bad([.. PngFixture.Header(), .. PngFixture.Chunk("IDAT", z), .. end]);
    }

    [Fact]
    public void RejectsHugeDeclarationsAndExpansionBeforeLargeAllocations()
    {
        var forged = PngFixture.Image();
        BinaryPrimitives.WriteInt32BigEndian(forged.AsSpan(33), int.MaxValue);
        foreach (var bytes in new[] { forged, PngFixture.Image(PngFixture.Header(int.MaxValue, 3)),
            PngFixture.Image(PngFixture.Header(8193, 1)), PngFixture.Image(PngFixture.Header(8192, 8192)),
            PngFixture.Image(PngFixture.Header(8000, 8000)), PngFixture.Image(rows: new byte[8 * 1024 * 1024]) })
        {
            long start = GC.GetAllocatedBytesForCurrentThread();
            var ex = Bad(bytes);
            Assert.True(GC.GetAllocatedBytesForCurrentThread() - start < 512 * 1024);
            if (bytes == forged) Assert.Contains("33", ex.Message);
        }
    }

    [Fact]
    public void GrayscaleTransparencyUsesOnlyTheLowByte()
    {
        var header = PngFixture.Header(color: 0);
        var trns = PngFixture.Chunk("tRNS", [1, 9]);
        Assert.Equal(new byte[] { 9, 9, 9, 0 }, Read(PngFixture.Image(header, [0, 9], trns)).Rgba.ToArray());
        Assert.Equal(new byte[] { 1, 1, 1, 255 }, Read(PngFixture.Image(header, [0, 1], trns)).Rgba.ToArray());
        Bad(PngFixture.Image(header, [0, 9], PngFixture.Chunk("tRNS", [9])));
        Bad(PngFixture.Image(header, [0, 9], [.. trns, .. trns]));
        trns[^1] ^= 1;
        Assert.Contains("CRC", Bad(PngFixture.Image(header, [0, 9], trns)).Message);
    }

    [Fact]
    public void RgbTransparencyUsesOnlyTheLowByteOfEachChannel()
    {
        var header = PngFixture.Header(2, color: 2);
        byte[] row = [0, 9, 72, 135, 9, 72, 136];
        var trns = PngFixture.Chunk("tRNS", [1, 9, 2, 72, 255, 135]);
        Assert.Equal(new byte[] { 9, 72, 135, 0, 9, 72, 136, 255 },
            Read(PngFixture.Image(header, row, trns)).Rgba.ToArray());
        Bad(PngFixture.Image(header, row, PngFixture.Chunk("tRNS", [9, 72, 135])));
        Bad([.. header, .. PngFixture.Chunk("IDAT", PngFixture.Compress(row)), .. trns, .. PngFixture.Chunk("IEND", [])]);
    }

    [Fact]
    public void ColorMetadataLeavesRawSamplesUntouched()
    {
        var gamma = PngFixture.Chunk("gAMA", [0, 0, 177, 143]);
        var srgb = PngFixture.Chunk("sRGB", [1]);
        var profile = PngFixture.Chunk("iCCP", [65, 0, 0, .. PngFixture.Compress([1, 2, 3])]);
        var expected = Read(PngFixture.Image()).Rgba.ToArray();
        foreach (var extra in new[] { srgb, profile })
            Assert.Equal(expected, Read(PngFixture.Image(extra: [.. gamma, .. extra])).Rgba.ToArray());
        Assert.Equal(expected, Read(PngFixture.Image(extra: [.. gamma, .. gamma])).Rgba.ToArray());
        Assert.Equal(expected, Read(PngFixture.Image(extra: [.. srgb, .. profile])).Rgba.ToArray());
        var rgb = PngFixture.Header(color: 2);
        byte[] row = [0, 11, 22, 33];
        Assert.Equal(Read(PngFixture.Image(rgb, row)).Rgba.ToArray(),
            Read(PngFixture.Image(rgb, row, [.. srgb, .. profile])).Rgba.ToArray());
    }

    [Theory]
    [InlineData("gAMA")]
    [InlineData("iCCP")]
    [InlineData("sRGB")]
    public void ColorMetadataAfterPaletteStillRequiresCorrectLengthAndCrc(string name)
    {
        var indexed = PngFixture.Header(color: 3);
        var palette = PngFixture.Chunk("PLTE", [11, 22, 33]);
        var metadata = PngFixture.Chunk(name, [0, 0, 177, 143]);
        var expected = Read(PngFixture.Image(indexed, [0, 0], palette)).Rgba.ToArray();
        byte[] FileWithChunk() => PngFixture.Image(indexed, [0, 0], [.. palette, .. metadata]);
        Assert.Equal(expected, Read(FileWithChunk()).Rgba.ToArray());
        metadata[^1] ^= 1;
        Assert.Contains("CRC", Bad(FileWithChunk()).Message);
        BinaryPrimitives.WriteInt32BigEndian(metadata, int.MaxValue);
        Assert.Contains("length", Bad(FileWithChunk()).Message);
    }

    [Fact]
    public void IgnoresLargeMetadataInFixedSpaceButChecksItsCrc()
    {
        var meta = PngFixture.Chunk("vpAg", new byte[2 * 1024 * 1024]);
        var big = PngFixture.Image(extra: meta);
        var small = PngFixture.Image(extra: PngFixture.Chunk("vpAg", [1]));
        var expected = Read(small).Rgba.ToArray();
        long start = GC.GetAllocatedBytesForCurrentThread();
        Read(small);
        long smallBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        start = GC.GetAllocatedBytesForCurrentThread();
        var image = Read(big);
        long bigBytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.True(bigBytes <= smallBytes + 16384, $"{smallBytes} vs {bigBytes}");
        Assert.Equal(expected, image.Rgba.ToArray());
        big[100] ^= 1;
        Assert.Contains("CRC", Bad(big).Message);
    }

    [Fact]
    public void MutatedFilesOnlyProduceDocumentedErrors()
    {
        var random = new Random(314159);
        var valid = PngFixture.Image(PngFixture.Header(13, 5), new byte[5 * (13 * 4 + 1)]);
        for (int i = 0; i < 1200; i++)
        {
            var copy = valid.ToArray();
            copy[random.Next(copy.Length)] ^= (byte)random.Next(1, 256);
            Bad(copy);
        }
    }
}
