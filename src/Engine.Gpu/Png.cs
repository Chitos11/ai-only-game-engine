using System.Buffers.Binary;
using System.IO.Compression;

namespace Engine.Gpu;

internal static class Png
{
    public static void Write(Stream output, int width, int height, byte[] rgba)
    {
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> bytes)
        {
            Span<byte> word = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(word, bytes.Length);
            output.Write(word);
            uint crc = uint.MaxValue;
            void Append(ReadOnlySpan<byte> part)
            {
                output.Write(part);
                foreach (byte b in part)
                {
                    crc ^= b;
                    for (int bit = 0; bit < 8; bit++) crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xedb88320u);
                }
            }
            Append(type);
            Append(bytes);
            BinaryPrimitives.WriteUInt32BigEndian(word, ~crc);
            output.Write(word);
        }
        byte[] header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 8;
        header[9] = 6;
        Chunk("IHDR"u8, header);
        using var buffer = new MemoryStream();
        using (var z = new ZLibStream(buffer, CompressionLevel.Fastest, true))
            for (int y = 0; y < height; y++)
            {
                z.WriteByte(0);
                z.Write(rgba, y * width * 4, width * 4);
            }
        Chunk("IDAT"u8, buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        Chunk("IEND"u8, []);
    }
}
