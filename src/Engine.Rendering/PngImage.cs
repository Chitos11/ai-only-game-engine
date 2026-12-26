using System.Buffers.Binary;
using System.IO.Compression;

namespace Engine.Rendering;

/// <summary>Uncorrected top-down RGBA8 with straight alpha. The caller owns the seekable input.</summary>
public sealed record PngImage(int Width, int Height, ReadOnlyMemory<byte> Rgba)
{
    public static PngImage Read(Stream input)
    {
        try
        {
            Span<byte> signature = stackalloc byte[8];
            input.ReadExactly(signature);
            if (!signature.SequenceEqual(Signature))
                throw new InvalidDataException("Expected a PNG file.");
            using var chunks = new PngChunks(input);
            chunks.Begin();
            if (!chunks.Kind.SequenceEqual("IHDR"u8) || chunks.Size != 13)
                throw chunks.Error("Expected a 13-byte IHDR first.");
            var decoder = new Decoder(chunks.Payload(13), chunks);
            chunks.Next();
            return decoder.Decode(input);
        }
        catch (EndOfStreamException ex) { throw new InvalidDataException("Truncated PNG.", ex); }
    }

    private static ReadOnlySpan<byte> Signature => [137, 80, 78, 71, 13, 10, 26, 10];

    private sealed class Decoder
    {
        private const string Export = "Export as a non-interlaced, single-frame 8-bit RGBA PNG.";
        private readonly PngChunks chunks;
        private readonly int width, height, depth, color, stride, rowBytes;
        private byte[] palette = [], transparent = [];

        public Decoder(byte[] header, PngChunks chunks)
        {
            this.chunks = chunks;
            width = BinaryPrimitives.ReadInt32BigEndian(header);
            height = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
            if (width is < 1 or > 8192 || height is < 1 or > 8192 || (long)width * height > 64_000_000)
                throw chunks.Error("Use sides from 1 to 8192 and at most 64000000 pixels.");
            depth = header[8];
            color = header[9];
            if (header[10] != 0 || header[11] != 0 || header[12] != 0)
                throw chunks.Error($"Unsupported compression, filter method or interlace. {Export}");
            stride = (color, depth) switch
            {
                (0, 8) or (3, 1 or 2 or 4 or 8) => 1,
                (2, 8) => 3,
                (4, 8) => 2,
                (6, 8) => 4,
                _ => throw chunks.Error($"Unsupported color type {color} or bit depth {depth}. {Export}")
            };
            rowBytes = (width * depth * stride + 7) / 8;
        }

        public PngImage Decode(Stream input)
        {
            long data = -1;
            bool gamma = false, profile = false;
            while (true)
            {
                switch (System.Text.Encoding.ASCII.GetString(chunks.Kind))
                {
                    case "PLTE":
                        if (data >= 0 || palette.Length > 0 || transparent.Length > 0 || color is 0 or 4 ||
                            chunks.Size == 0 || chunks.Size % 3 != 0 || chunks.Size / 3 > (1 << depth))
                            throw chunks.Error("Invalid or misplaced PLTE.");
                        palette = chunks.Payload(768);
                        break;
                    case "tRNS":
                        if (data >= 0 || transparent.Length > 0 || color is 4 or 6 ||
                            color == 3 && (chunks.Size == 0 || chunks.Size > palette.Length / 3) ||
                            color == 0 && chunks.Size != 2 || color == 2 && chunks.Size != 6)
                            throw chunks.Error("Invalid or misplaced tRNS.");
                        transparent = chunks.Payload(256);
                        if (color != 3)
                            for (int i = 0; i < transparent.Length; i += 2)
                                if (transparent[i] != 0) throw chunks.Error("tRNS samples must fit 8 bits.");
                        break;
                    case "IDAT":
                        if (data >= 0) throw chunks.Error("Expected consecutive IDAT chunks.");
                        if (color == 3 && palette.Length == 0) throw chunks.Error("Indexed PNG requires PLTE before IDAT.");
                        data = chunks.Offset;
                        // Check exact expansion with row-sized storage before trusting even legal dimensions.
                        Inflate(null);
                        do
                        {
                            if (chunks.Size != 0) throw chunks.Error("Excess compressed data.");
                            chunks.Next();
                        }
                        while (chunks.Kind.SequenceEqual("IDAT"u8));
                        continue;
                    case "IEND":
                        if (data < 0 || chunks.Size != 0) throw chunks.Error("Expected empty IEND after IDAT.");
                        chunks.Finish();
                        if (input.Position != input.Length) throw chunks.Error("Unexpected data after IEND.");
                        input.Position = data;
                        chunks.Begin();
                        var pixels = new byte[width * height * 4];
                        Inflate(pixels);
                        input.Position = input.Length;
                        return new(width, height, pixels);
                    case "acTL" or "fcTL" or "fdAT":
                        throw chunks.Error($"Animated PNG is unsupported. {Export}");
                    case "gAMA" or "iCCP" or "sRGB":
                        bool isGamma = chunks.Kind.SequenceEqual("gAMA"u8);
                        if (data >= 0 || palette.Length != 0 || (isGamma ? gamma : profile) ||
                            isGamma && chunks.Size != 4 || chunks.Kind.SequenceEqual("sRGB"u8) && chunks.Size != 1)
                            throw chunks.Error("Invalid or misplaced color metadata.");
                        if (isGamma) gamma = true;
                        else profile = true;
                        break;
                    default:
                        if (chunks.Critical) throw chunks.Error($"Unknown or misplaced critical chunk. {Export}");
                        break;
                }
                chunks.Next();
            }
        }

        private void Inflate(byte[]? pixels)
        {
            using var inflater = new ZLibStream(chunks, CompressionMode.Decompress, leaveOpen: true);
            var row = new byte[rowBytes + 1];
            var previous = new byte[row.Length];
            for (int y = 0; y < height; y++)
            {
                inflater.ReadExactly(row);
                if (row[0] > 4) throw chunks.Error("Invalid PNG row filter.");
                if (pixels == null && color != 3) continue;
                Unfilter(row, previous);
                Expand(row.AsSpan(1), pixels, y);
                (previous, row) = (row, previous);
            }
            if (inflater.ReadByte() != -1) throw chunks.Error("Too much decompressed data.");
        }

        private void Unfilter(byte[] row, byte[] previous)
        {
            if (row[0] == 0) return;
            for (int i = 1; i <= rowBytes; i++)
            {
                int left = i > stride ? row[i - stride] : 0;
                int up = previous[i];
                int predictor = row[0] switch
                {
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    _ => Paeth(left, up, i > stride ? previous[i - stride] : 0)
                };
                row[i] = unchecked((byte)(row[i] + predictor));
            }
        }

        private static int Paeth(int left, int up, int corner)
        {
            int l = Math.Abs(up - corner), u = Math.Abs(left - corner), c = Math.Abs(left + up - 2 * corner);
            return l <= u && l <= c ? left : u <= c ? up : corner;
        }

        private void Expand(ReadOnlySpan<byte> row, byte[]? pixels, int y)
        {
            if (color == 6)
            {
                row.CopyTo(pixels.AsSpan(y * rowBytes, rowBytes));
                return;
            }
            for (int x = 0; x < width; x++)
            {
                int i = x * stride;
                byte r, g, b, a = 255;
                if (color == 3)
                {
                    int bit = x * depth;
                    int index = row[bit / 8] >> (8 - depth - bit % 8) & ((1 << depth) - 1);
                    if (3 * index >= palette.Length) throw chunks.Error("Color index outside the palette.");
                    if (pixels == null) continue;
                    r = palette[3 * index];
                    g = palette[3 * index + 1];
                    b = palette[3 * index + 2];
                    if (index < transparent.Length) a = transparent[index];
                }
                else if (color == 2)
                {
                    r = row[i];
                    g = row[i + 1];
                    b = row[i + 2];
                    if (transparent.Length > 0 && r == transparent[1] && g == transparent[3] && b == transparent[5]) a = 0;
                }
                else
                {
                    r = g = b = row[i];
                    if (color == 4) a = row[i + 1];
                    else if (transparent.Length > 0 && r == transparent[1]) a = 0;
                }
                int start = (y * width + x) * 4;
                pixels![start] = r;
                pixels[start + 1] = g;
                pixels[start + 2] = b;
                pixels[start + 3] = a;
            }
        }
    }
}
