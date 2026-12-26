using System.Buffers.Binary;
using NVorbis;

namespace Engine.Cli;

internal sealed record AudioFile(string Path, int Rate, int Channels, long Frames, int Width, long Offset,
    long FirstPageEnd = 0, long LastPageStart = 0)
{
    public static AudioFile Open(string path, bool music)
    {
        if (System.IO.Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            return Wave(path);
        if (!music || !System.IO.Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(music ? "Expected PCM WAV or Ogg Vorbis." : "Effects require PCM WAV.");
        return Vorbis(path);
    }

    // Validate bounded RIFF chunks without decoding or allocating a buffer for the sample data.
    private static AudioFile Wave(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 12 || !reader.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8))
            throw new InvalidDataException("Expected a RIFF WAV file.");
        long end = 8L + reader.ReadUInt32();
        if (end < 12 || end > stream.Length || !reader.ReadBytes(4).AsSpan().SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Invalid or truncated WAV header.");

        int alignment = 0, channels = 0, bits = 0;
        uint rate = 0;
        long offset = 0;
        uint dataBytes = 0;
        while (stream.Position < end)
        {
            if (end - stream.Position < 8) throw new InvalidDataException("Truncated WAV chunk header.");
            var id = reader.ReadBytes(4).AsSpan();
            uint size = reader.ReadUInt32();
            long next = stream.Position + size + (size & 1);
            if (next > end) throw new InvalidDataException("Truncated WAV chunk.");
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || alignment != 0) throw new InvalidDataException("Invalid WAV fmt chunk.");
                if (reader.ReadUInt16() != 1) throw new InvalidDataException("Only uncompressed PCM WAV is supported.");
                channels = reader.ReadUInt16();
                rate = reader.ReadUInt32();
                uint byteRate = reader.ReadUInt32();
                alignment = reader.ReadUInt16();
                bits = reader.ReadUInt16();
                if (channels is < 1 or > 2 || rate is 0 or > 384000 || bits is not (8 or 16 or 24 or 32) ||
                    alignment != channels * (bits / 8) || byteRate != (long)rate * alignment)
                    throw new InvalidDataException(
                        "Invalid PCM frame format. Use 1 or 2 channels, 8, 16, 24 or 32 bits and 1 to 384000 Hz.");
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (size == 0 || dataBytes != 0) throw new InvalidDataException("Empty or duplicate WAV data chunk.");
                offset = stream.Position;
                dataBytes = size;
            }
            stream.Position = next;
        }
        if (alignment == 0 || dataBytes == 0 || dataBytes % alignment != 0)
            throw new InvalidDataException("Expected WAV fmt and nonempty data with complete PCM frames.");
        return new(path, (int)rate, channels, dataBytes / alignment, bits / 8, offset);
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(value =>
    {
        uint crc = (uint)value << 24;
        for (int bit = 0; bit < 8; bit++) crc = (crc << 1) ^ ((crc >> 31) * 0x04c11db7u);
        return crc;
    }).ToArray();

    // Validate the individual lengths as well as the packet bound before the decoder
    // can use a vendor string, user comment or comment count as an allocation size.
    private static bool ValidComments(ReadOnlySpan<byte> packet)
    {
        static bool SkipString(ref ReadOnlySpan<byte> data)
        {
            if (data.Length < 4) return false;
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(data);
            if (size > data.Length - 4) return false;
            data = data[(4 + (int)size)..];
            return true;
        }

        if (!SkipString(ref packet) || packet.Length < 4) return false;
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(packet);
        packet = packet[4..];
        if (count > packet.Length / 4) return false;
        for (uint i = 0; i < count; i++)
            if (!SkipString(ref packet)) return false;
        return !packet.IsEmpty && (packet[0] & 1) == 1;
    }

    // Check the container a page at a time before passing lengths to the decoder. Only one logical
    // stream is supported. Neither the compressed file nor decoded audio is accumulated here.
    private static AudioFile Vorbis(string path)
    {
        using var file = File.OpenRead(path);
        var page = new byte[65536];
        using var comments = new MemoryStream();
        int packet = 0, length = 0;
        uint serial = 0, sequence = 0;
        long frames = 0, firstPageEnd = 0, lastPageStart = 0;
        bool end = false;
        Span<byte> prefix = stackalloc byte[30];
        static InvalidDataException Bad() => new("Invalid or truncated Ogg Vorbis stream.");
        while (file.Position < file.Length)
        {
            if (end || file.Length - file.Position < 27) throw Bad();
            file.ReadExactly(page.AsSpan(0, 27));
            int segments = page[26];
            int body = 27 + segments;
            file.ReadExactly(page.AsSpan(27, segments));
            int size = body;
            for (int i = 27; i < body; ++i) size += page[i];
            file.ReadExactly(page.AsSpan(body, size - body));
            byte flags = page[5];
            uint id = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(14));
            if (sequence == 0) serial = id;
            if (!page.AsSpan(0, 5).SequenceEqual("OggS\0"u8) || id != serial || flags > 7 ||
                ((flags & 2) != 0) != (sequence == 0) || ((flags & 1) != 0) != (length != 0) ||
                BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(18)) != sequence++) throw Bad();
            uint expected = BinaryPrimitives.ReadUInt32LittleEndian(page.AsSpan(22));
            page.AsSpan(22, 4).Clear();
            uint crc = 0;
            foreach (byte b in page.AsSpan(0, size))
                crc = (crc << 8) ^ CrcTable[(crc >> 24) ^ b];
            if (crc != expected) throw Bad();
            for (int i = 27; i < 27 + segments; ++i)
            {
                int count = page[i];
                if (packet < 3 && length < prefix.Length)
                    page.AsSpan(body, Math.Min(count, prefix.Length - length)).CopyTo(prefix[length..]);
                length += count;
                if (length > 1024 * 1024) throw new InvalidDataException("Ogg packet exceeds 1 MiB.");
                if (packet == 1) comments.Write(page, body, count);
                body += count;
                if (count == 255) continue;
                if (packet < 3 && (length < 7 || prefix[0] != 1 + 2 * packet || !prefix[1..7].SequenceEqual("vorbis"u8)))
                    throw Bad();
                if (packet == 0 && (length != 30 || BinaryPrimitives.ReadUInt32LittleEndian(prefix[7..]) != 0 ||
                    prefix[11] is < 1 or > 2 || prefix[29] != 1 ||
                    BinaryPrimitives.ReadUInt32LittleEndian(prefix[12..]) is 0 or > 384000 ||
                    (prefix[28] & 15) < 6 || (prefix[28] >> 4) > 13 || (prefix[28] & 15) > (prefix[28] >> 4))) throw Bad();
                if (packet == 1 && !ValidComments(comments.GetBuffer().AsSpan(7, length - 7))) throw Bad();
                packet++;
                length = 0;
            }
            end = (flags & 4) != 0;
            long granule = BinaryPrimitives.ReadInt64LittleEndian(page.AsSpan(6));
            if (packet > 3 && firstPageEnd == 0 && granule > 0) firstPageEnd = granule;
            if (end) frames = granule;
            else if (granule > 0) lastPageStart = granule;
        }
        if (!end || length != 0 || packet < 4 || frames <= 0 || frames > long.MaxValue / 48000) throw Bad();
        try
        {
            using var reader = new VorbisReader(path);
            if (reader.TotalSamples != frames || reader.ReadSamples(stackalloc float[2]) == 0) throw Bad();
            return new(path, reader.SampleRate, reader.Channels, frames, 0, 0, firstPageEnd, lastPageStart);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException("Invalid Ogg Vorbis data.", ex);
        }
    }
}

// Bounded native-rate cache. Interpolate across the actual loop edge, never back into the intro.
internal sealed class SampleReader : IDisposable
{
    private readonly SoundAsset asset;
    private readonly AudioFile source;
    private readonly FileStream file;
    private VorbisReader? ogg;
    private readonly byte[] bytes;
    private readonly float[] samples;
    private long first = -1, index;
    private int count, fraction;
    private long previous = -1;
    private (float Left, float Right) previousSample;

    public SampleReader(SoundAsset asset)
    {
        this.asset = asset;
        source = asset.Source;
        samples = new float[4096 * source.Channels];
        bytes = new byte[samples.Length * source.Width];
        file = File.Open(source.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (source.Width == 0)
        {
            try { ogg = new VorbisReader(file, false); }
            catch { file.Dispose(); throw; }
        }
    }

    public void Dispose()
    {
        ogg?.Dispose();
        file.Dispose();
    }

    private void PositionVorbis(long at)
    {
        long cursor = first < 0 ? 0 : first + count;
        if (at < cursor)
        {
            // NVorbis 0.10.5 can offset a seek within the first audio page by the
            // codec's overlap or final padding. Start that page with a fresh decoder.
            // Seek before the last page as well, since its granule can trim the final packet.
            long leadIn = Math.Min(at, source.LastPageStart) - 4096;
            if (leadIn <= source.FirstPageEnd + 4096)
            {
                ogg!.Dispose();
                file.Position = 0;
                ogg = new VorbisReader(file, false);
                cursor = 0;
            }
            else
            {
                cursor = leadIn;
                ogg!.SamplePosition = cursor;
            }
        }
        while (cursor < at)
        {
            int skip = (int)Math.Min(at - cursor, 4096) * source.Channels;
            if (ogg!.ReadSamples(samples, 0, skip) != skip)
                throw new InvalidDataException("Unexpected end of Vorbis samples.");
            cursor += skip / source.Channels;
        }
    }

    private void Read(long at)
    {
        int frames = (int)Math.Min(4096, source.Frames - at);
        int size = frames * source.Channels;
        if (ogg != null)
        {
            PositionVorbis(at);
            if (ogg.ReadSamples(samples, 0, size) != size)
                throw new InvalidDataException("Unexpected end of Vorbis samples.");
        }
        else
        {
            int width = source.Width;
            file.Position = source.Offset + at * width * source.Channels;
            file.ReadExactly(bytes.AsSpan(0, size * width));
            for (int i = 0; i < size; i++)
            {
                var data = bytes.AsSpan(i * width, width);
                samples[i] = width switch
                {
                    1 => (data[0] - 128) / 128f,
                    2 => BinaryPrimitives.ReadInt16LittleEndian(data) / 32768f,
                    3 => ((data[0] << 8) | (data[1] << 16) | (data[2] << 24)) / 2147483648f,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(data) / 2147483648f
                };
            }
        }
        first = at;
        count = frames;
    }

    private (float Left, float Right) Sample(long at)
    {
        // The interpolation neighbour can replace the cache while a low-rate source still
        // needs the previous frame. Keep that frame to avoid seeking backwards on the next call.
        if (at == previous) return previousSample;
        if (first < 0 || at < first || at >= first + count)
        {
            if (count > 0)
            {
                previous = first + count - 1;
                int last = count * source.Channels;
                previousSample = (samples[last - source.Channels], samples[last - 1]);
            }
            Read(at);
        }
        int i = (int)(at - first) * source.Channels;
        return (samples[i], samples[i + source.Channels - 1]);
    }

    public int Read(Span<float> stereo)
    {
        int written = 0;
        while (written < stereo.Length && index < source.Frames)
        {
            var a = Sample(index);
            var b = fraction == 0 ? a : Sample(index + 1 < source.Frames ? index + 1 :
                asset.Loop ? asset.LoopStart : index);
            float f = fraction / 48000f;
            stereo[written++] = (a.Left + (b.Left - a.Left) * f) * asset.Volume;
            stereo[written++] = (a.Right + (b.Right - a.Right) * f) * asset.Volume;
            // Preserve the remainder across every wrap, including multiple wraps per output frame.
            fraction += source.Rate;
            index += fraction / 48000;
            fraction %= 48000;
            if (index >= source.Frames && asset.Loop)
                index = asset.LoopStart + (index - source.Frames) % (source.Frames - asset.LoopStart);
        }
        return written;
    }
}
