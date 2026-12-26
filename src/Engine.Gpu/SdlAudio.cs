using System.Runtime.InteropServices;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>Short, preconverted WAVs. Only the main thread touches the voices and the SDL stream.</summary>
internal sealed class SdlAudio : IDisposable
{
    static readonly AudioSpec Format = new() { Freq = 48000, Channels = 2, Format = AudioFormat.AudioF32LE };
    internal const int Limit = 16;
    readonly Dictionary<string, float[]> clips = new(StringComparer.Ordinal);
    readonly List<ReadOnlyMemory<float>> voices = new(Limit);
    readonly float[] block = new float[960]; // ten milliseconds of stereo
    readonly Action<string> warn;
    nint stream;
    bool active, warned;
    long retryAt;
    public bool Connected => stream != 0;

    public SdlAudio(IReadOnlyDictionary<string, string> files, Action<string> warn)
    {
        this.warn = warn;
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
        if (!active) active = InitSubSystem(InitFlags.Audio);
        if (active) stream = OpenAudioDeviceStream(AudioDeviceDefaultPlayback, in Format, null!, 0);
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
        if (voices.Count == Limit) voices.RemoveAt(0);
        voices.Add(clips[name]);
    }

    internal void Mix(Span<float> destination)
    {
        destination.Clear();
        for (int i = voices.Count - 1; i >= 0; --i)
        {
            var voice = voices[i];
            int count = Math.Min(voice.Length, destination.Length);
            for (int j = 0; j < count; ++j) destination[j] += voice.Span[j];
            if (count == voice.Length) voices.RemoveAt(i);
            else voices[i] = voice[count..];
        }
        for (int i = 0; i < destination.Length; ++i) destination[i] = Math.Clamp(destination[i], -1, 1);
    }

    public void Pump()
    {
        if (!Connected && Environment.TickCount64 >= retryAt) Connect();
        if (!Connected || voices.Count == 0) return;
        int queued = GetAudioStreamQueued(stream);
        if (queued < 0) { Disconnect(); return; }
        var bytes = MemoryMarshal.AsBytes(block.AsSpan());
        while (voices.Count != 0 && queued < 4 * bytes.Length)
        {
            Mix(block);
            if (!PutAudioStreamData(stream, bytes, bytes.Length)) { Disconnect(); return; }
            queued += bytes.Length;
        }
    }

    void Close()
    {
        voices.Clear();
        if (Connected) DestroyAudioStream(stream);
        stream = 0;
    }

    public void Dispose()
    {
        Close();
        if (active) QuitSubSystem(InitFlags.Audio);
        active = false;
    }
}
