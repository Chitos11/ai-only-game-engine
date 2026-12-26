using System.Runtime.InteropServices;
using Engine.Cli;
using static SDL3.SDL;

namespace Engine.Gpu;

/// <summary>The output device requests PCM on its own thread, independently of presentation.</summary>
internal sealed class SdlAudio : IDisposable
{
    static readonly AudioSpec Format = new() { Freq = 48000, Channels = 2, Format = AudioFormat.AudioF32LE };
    internal const int Limit = SoundMixer.Limit;
    internal SoundMixer Mixer { get; }
    readonly AudioStreamCallback callback;
    volatile bool failed;
    readonly float[] block = new float[960]; // ten milliseconds of stereo
    readonly Action<string> warn;
    nint stream;
    bool active, warned, warnedUnderrun;
    long retryAt;
    public bool Connected => stream != 0;

    public SdlAudio(IReadOnlyDictionary<string, string> files, Action<string> warn)
    {
        this.warn = warn;
        callback = Supply;
        Mixer = new(files, realtime: true);
        Connect();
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
        Mixer.Play(name);
    }

    internal void Mix(Span<float> destination) => Mixer.Mix(destination);
    internal bool Pause() => PauseAudioStreamDevice(stream);

    // SDL owns the stream lock here. Never call a device operation while holding the mixer lock.
    void Supply(nint _, nint output, int additional, int total)
    {
        while (additional > 0)
        {
            int count = Math.Min(block.Length, (additional + 7) / 8 * 2);
            var samples = block.AsSpan(0, count);
            Mixer.Mix(samples);
            var bytes = MemoryMarshal.AsBytes(samples);
            if (!PutAudioStreamData(output, bytes, bytes.Length)) { failed = true; break; }
            additional -= bytes.Length;
        }
    }

    public void Pump()
    {
        if (!warnedUnderrun && Mixer.Underrun)
        {
            warnedUnderrun = true;
            warn("Music data arrived late. Missing samples were replaced with silence.");
        }
        if (Connected && failed) Disconnect();
        if (!Connected && Environment.TickCount64 >= retryAt) Connect();
    }

    void Close()
    {
        if (Connected) DestroyAudioStream(stream);
        Mixer.ClearEffects();
        stream = 0;
    }

    public void Dispose()
    {
        Close();
        Mixer.Dispose();
        if (active) QuitSubSystem(InitFlags.Audio);
        active = false;
    }
}
