using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Engine.Audio;

/// <summary>48 kHz stereo mixer. Play queues a file. Read mixes offline, or StartOutput connects a Windows device.</summary>
public sealed class AudioMixer : ISampleProvider, IDisposable
{
    private sealed class Voice : IDisposable
    {
        private readonly WaveStream _stream;
        private ISampleProvider _source;
        private readonly bool _loop;
        private int _delay;
        private readonly float _left, _right;
        public string Bus { get; }

        public Voice(string path, string bus, float gain, float pan, bool loop, int delay)
        {
            Bus = bus;
            _delay = delay;
            _loop = loop;
            _left = gain * Math.Min(1, 1 - pan);
            _right = gain * Math.Min(1, 1 + pan);
            _stream = Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".wav" => new WaveFileReader(path),
                ".ogg" => new VorbisWaveReader(path),
                _ => throw new NotSupportedException("Expected WAV or Ogg Vorbis.")
            };
            try { _source = ConvertStream(); }
            catch { _stream.Dispose(); throw; }
        }

        private ISampleProvider ConvertStream()
        {
            ISampleProvider samples = _stream.ToSampleProvider();
            if (samples.WaveFormat.Channels == 1) samples = new MonoToStereoSampleProvider(samples);
            if (samples.WaveFormat.Channels != 2) throw new NotSupportedException("Only mono or stereo files are supported.");
            return samples.WaveFormat.SampleRate == Rate ? samples : new WdlResamplingSampleProvider(samples, Rate);
        }

        public bool Mix(Span<float> output, float gain, Span<float> scratch)
        {
            int skipped = Math.Min(output.Length / 2, _delay);
            output = output[(skipped * 2)..];
            _delay -= skipped;
            bool restarted = false;
            while (!output.IsEmpty)
            {
                int count = _source.Read(scratch[..Math.Min(scratch.Length, output.Length)]);
                if (count == 0)
                {
                    if (!_loop || restarted) return false;
                    _stream.Position = 0;
                    _source = ConvertStream();
                    restarted = true;
                    continue;
                }
                if ((count & 1) != 0) throw new InvalidDataException("Truncated stereo frame.");
                restarted = false;
                for (int i = 0; i < count; i += 2)
                {
                    output[i] += scratch[i] * gain * _left;
                    output[i + 1] += scratch[i + 1] * gain * _right;
                }
                output = output[count..];
            }
            return true;
        }

        public void Dispose() => _stream.Dispose();
    }

    private const int Rate = 48000;
    private readonly Lock _gate = new();
    private readonly Dictionary<int, Voice> _voices = [];
    private readonly Dictionary<string, float> _gains = [];
    private readonly float[] _scratch = new float[4096];
    private WaveOut? _device;
    private int _next;
    private bool _disposed;

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate, 2);
    public int Playing { get { lock (_gate) return _voices.Count; } }

    public int Play(string path, string bus = "effects", float gain = 1, float pan = 0, bool loop = false, int delayFrames = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bus);
        ValidateGain(gain);
        if (!(pan is >= -1 and <= 1)) throw new ArgumentOutOfRangeException(nameof(pan));
        ArgumentOutOfRangeException.ThrowIfNegative(delayFrames);
        var voice = new Voice(path, bus, gain, pan, loop, delayFrames);
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                int id = checked(++_next);
                _voices.Add(id, voice);
                return id;
            }
        }
        catch { voice.Dispose(); throw; }
    }

    public void SetGain(string bus, float gain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bus);
        ValidateGain(gain);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _gains[bus] = gain;
        }
    }

    private static void ValidateGain(float gain)
    {
        if (!(gain is >= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(gain));
    }

    public bool Stop(int id)
    {
        lock (_gate)
        {
            if (!_voices.Remove(id, out var voice)) return false;
            voice.Dispose();
            return true;
        }
    }

    public int Read(Span<float> buffer)
    {
        if ((buffer.Length & 1) != 0) throw new ArgumentException("Use whole stereo frames.");
        buffer.Clear();
        lock (_gate)
        {
            if (_disposed) return buffer.Length;
            foreach (var (id, voice) in _voices)
            {
                if (voice.Mix(buffer, _gains.GetValueOrDefault(voice.Bus, 1f), _scratch)) continue;
                _voices.Remove(id);
                voice.Dispose();
            }
        }
        for (int i = 0; i < buffer.Length; i++) buffer[i] = Math.Clamp(buffer[i], -1f, 1f);
        return buffer.Length;
    }

    /// <summary>Call on the host thread, once. Do not also consume Read from a second output.</summary>
    public void StartOutput()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_device != null) throw new InvalidOperationException("Output is already running.");
        var output = new WaveOut();
        try
        {
            output.Init(new SampleToWaveProvider16(this));
            output.Play();
            _device = output;
        }
        catch { output.Dispose(); throw; }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var voice in _voices.Values) voice.Dispose();
            _voices.Clear();
        }
        _device?.Dispose();
    }
}
