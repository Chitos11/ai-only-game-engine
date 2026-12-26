using System.Runtime.InteropServices;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>The output device requests PCM on its own thread, independently of presentation.</summary>
internal sealed class SdlAudio : IDisposable
{
    static readonly AudioSpec Format = new() { Freq = 48000, Channels = 2, Format = AudioFormat.AudioF32LE };
    internal const int Limit = 16;
    readonly Dictionary<string, float[]> clips = new(StringComparer.Ordinal);
    readonly AudioMixer voices = new();
    readonly AudioStreamCallback callback;
    volatile bool failed;
    readonly float[] block = new float[960]; // ten milliseconds of stereo
    readonly Action<string> warn;
    nint stream;
    bool active, warned;
    long retryAt;
    public bool Connected => stream != 0;

    public SdlAudio(IReadOnlyDictionary<string, string> files, Action<string> warn)
    {
        this.warn = warn;
        callback = Supply;
        foreach (var (name, file) in files) clips.Add(name, Decode(file));
        Connect();
    }

    static float[] Decode(string path)
    {
        if (!LoadWAV(path, out var source, out var raw, out uint bytes))
            throw new InvalidDataException("Cannot decode WAV. " + GetError());
        try
        {
            if (!ConvertAudioSamples(in source, raw, checked((int)bytes), in Format, out var data, out int length))
                throw new InvalidDataException("Cannot convert WAV. " + GetError());
            try
            {
                float[] samples = new float[length / sizeof(float)];
                Marshal.Copy(data, samples, 0, samples.Length);
                return samples;
            }
            finally { Free(data); }
        }
        finally { Free(raw); }
    }

    public void Connect()
    {
        if (Connected) return;
        failed = false;
        if (!active) active = InitSubSystem(InitFlags.Audio);
        if (active) stream = OpenAudioDeviceStream(AudioDeviceDefaultPlayback, in Format, callback, 0);
        if (!Connected || !ResumeAudioStreamDevice(stream)) Disconnect();
    }

    public void Disconnect()
    {
        Close();
        retryAt = Environment.TickCount64 + 2000;
        if (warned) return;
        warned = true;
        warn("Audio output unavailable. Continuing silently until a device is available.");
    }

    public void Play(string name)
    {
        if (!Connected) return;
        voices.Add(clips[name]);
    }

    internal void Mix(Span<float> destination) => voices.Mix(destination);
    internal bool Pause() => PauseAudioStreamDevice(stream);

    // SDL owns the stream lock here. Never call a device operation while holding the mixer lock.
    void Supply(nint _, nint output, int additional, int total)
    {
        while (additional > 0)
        {
            int count = Math.Min(block.Length, (additional + 7) / 8 * 2);
            var samples = block.AsSpan(0, count);
            voices.Mix(samples);
            var bytes = MemoryMarshal.AsBytes(samples);
            if (!PutAudioStreamData(output, bytes, bytes.Length)) { failed = true; break; }
            additional -= bytes.Length;
        }
    }

    public void Pump()
    {
        if (Connected && failed) Disconnect();
        if (!Connected && Environment.TickCount64 >= retryAt) Connect();
    }

    void Close()
    {
        if (Connected) DestroyAudioStream(stream);
        voices.Clear();
        stream = 0;
    }

    public void Dispose()
    {
        Close();
        if (active) QuitSubSystem(InitFlags.Audio);
        active = false;
    }
}

internal sealed class AudioMixer
{
    readonly List<ReadOnlyMemory<float>> voices = new(SdlAudio.Limit);

    internal void Add(float[] clip)
    {
        lock (voices)
        {
            if (voices.Count == SdlAudio.Limit) voices.RemoveAt(0);
            voices.Add(clip);
        }
    }

    internal void Clear()
    {
        lock (voices) voices.Clear();
    }

    internal void Mix(Span<float> destination)
    {
        destination.Clear();
        lock (voices)
        {
            for (int i = voices.Count - 1; i >= 0; --i)
            {
                var voice = voices[i];
                int count = Math.Min(voice.Length, destination.Length);
                for (int j = 0; j < count; ++j) destination[j] += voice.Span[j];
                if (count == voice.Length) voices.RemoveAt(i);
                else voices[i] = voice[count..];
            }
        }
        for (int i = 0; i < destination.Length; ++i) destination[i] = Math.Clamp(destination[i], -1, 1);
    }
}
