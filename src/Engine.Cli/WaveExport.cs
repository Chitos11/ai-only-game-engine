using System.Buffers.Binary;

namespace Engine.Cli;

/// <summary>Render the interval of each observed state, including the final tick.</summary>
internal sealed class WaveExport : IDisposable
{
    private readonly SoundMixer mixer;
    private readonly PendingFile file;
    private readonly int tickRate;
    private readonly float[] samples = new float[2048];
    private readonly byte[] bytes = new byte[4096];
    private const int MinimumSilentFrames = 480; // 10 ms at 48 kHz
    private readonly List<object> silence = [];
    private long silenceCount, silentFrames;
    private long position;
    private long? quiet;

    internal WaveExport(string path, int rate, SoundAssets assets)
    {
        if (!Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("sound --out requires a new .wav file.");
        tickRate = rate;
        mixer = new(assets);
        file = new(path, "--out");
        file.Stream.Position = 44;
    }

    internal void At(long tick, string? music, IReadOnlyList<string> effects)
    {
        Advance(tick);
        mixer.SetMusic(music);
        foreach (string name in effects) mixer.Play(name);
    }

    private void EndSilence()
    {
        if (quiet is long from && position - from >= MinimumSilentFrames)
        {
            ++silenceCount;
            silentFrames += position - from;
            if (silence.Count < 100) silence.Add(new { from, to = position });
        }
        quiet = null;
    }

    private void Advance(long tick)
    {
        Int128 target = (Int128)tick * 48000 / tickRate;
        if (target > (uint.MaxValue - 36) / 4) throw new InvalidDataException("Recording exceeds the RIFF WAV limit.");
        while (position < (long)target)
        {
            int count = (int)Math.Min(samples.Length / 2, (long)target - position);
            mixer.Mix(samples.AsSpan(0, count * 2));
            for (int i = 0; i < count; i++)
            {
                short left = Quantize(samples[i * 2]), right = Quantize(samples[i * 2 + 1]);
                if (left == 0 && right == 0) quiet ??= position;
                else EndSilence();
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4), left);
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 4 + 2), right);
                position++;
            }
            file.Stream.Write(bytes, 0, count * 4);
        }

        static short Quantize(float x) => (short)Math.Clamp(MathF.Round(x * 32768), -32768f, 32767f);
    }

    internal object Finish(long tick)
    {
        Advance(tick + 1);
        EndSilence();
        file.Stream.Position = 0;
        using (var writer = new BinaryWriter(file.Stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("RIFF"u8);
            writer.Write((uint)(36 + position * 4));
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)2);
            writer.Write(48000);
            writer.Write(192000);
            writer.Write((short)4);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write((uint)(position * 4));
        }
        file.Publish();
        return new { rate = 48000, channels = 2, frames = position, seconds = position / 48000d,
            mixer.Peak, mixer.ClippedSamples, silence, silenceCount, silentFrames, mixer.DroppedEffects };
    }

    public void Dispose()
    {
        mixer.Dispose();
        file.Dispose();
    }
}
