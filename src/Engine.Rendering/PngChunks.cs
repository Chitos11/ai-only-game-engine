using System.Buffers.Binary;

namespace Engine.Rendering;

/// <summary>Validates PNG chunks as they are consumed. The stream view exposes only consecutive IDAT payloads.</summary>
internal sealed class PngChunks(Stream input) : Stream
{
    private static readonly uint[] Table = CrcTable();
    private readonly byte[] header = new byte[8];
    private readonly byte[] scratch = new byte[8192];
    private uint crc;
    private int remaining;
    public long Offset { get; private set; }
    public int Size => remaining;
    public ReadOnlySpan<byte> Kind => header.AsSpan(4);
    public bool Critical => (header[4] & 32) == 0;
    public InvalidDataException Error(string reason) => new($"PNG chunk at byte {Offset}: {reason}");

    private static uint[] CrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint c = i;
            for (int bit = 0; bit < 8; bit++) c = (c >> 1) ^ ((c & 1) * 0xedb88320u);
            table[i] = c;
        }
        return table;
    }

    private void Update(ReadOnlySpan<byte> bytes)
    {
        foreach (byte b in bytes) crc = (crc >> 8) ^ Table[(byte)(crc ^ b)];
    }

    public void Begin()
    {
        Offset = input.Position;
        if (input.Length - Offset < 12) throw Error("Missing or truncated chunk.");
        input.ReadExactly(header);
        remaining = BinaryPrimitives.ReadInt32BigEndian(header);
        if (remaining < 0 || remaining > input.Length - input.Position - 4)
            throw Error("Invalid length or truncated payload.");
        foreach (byte b in Kind)
            if (!char.IsAsciiLetter((char)b)) throw Error("Invalid chunk name.");
        if ((header[6] & 32) != 0) throw Error("Invalid reserved bit.");
        crc = uint.MaxValue;
        Update(Kind);
    }

    private void Consume(Span<byte> bytes)
    {
        input.ReadExactly(bytes);
        remaining -= bytes.Length;
        Update(bytes);
    }

    // Only IHDR, PLTE and tRNS use this path. Their sizes have small format-specific limits.
    public byte[] Payload(int max)
    {
        if (remaining > max) throw Error("Oversized chunk.");
        var bytes = new byte[remaining];
        Consume(bytes);
        return bytes;
    }

    public void Finish()
    {
        while (remaining > 0) Consume(scratch.AsSpan(0, Math.Min(remaining, scratch.Length)));
        input.ReadExactly(scratch.AsSpan(0, 4));
        if (BinaryPrimitives.ReadUInt32BigEndian(scratch) != ~crc) throw Error("Incorrect CRC.");
    }

    public void Next()
    {
        Finish();
        Begin();
    }

    public override int Read(Span<byte> buffer)
    {
        if (buffer.IsEmpty) return 0;
        while (remaining == 0)
        {
            Next();
            // Only the inflater can signal a clean end. An EOF here could hide a missing zlib trailer.
            if (!Kind.SequenceEqual("IDAT"u8)) throw Error("Truncated compressed image data.");
        }
        int n = Math.Min(buffer.Length, remaining);
        Consume(buffer[..n]);
        return n;
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
