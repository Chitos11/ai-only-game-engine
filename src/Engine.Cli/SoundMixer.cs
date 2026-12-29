namespace Engine.Cli;

/// <summary>Player preferences. Keep these on the window session, outside the simulation.</summary>
public sealed class AudioLevels
{
    private volatile float master = 1, music = 1, effects = 1;
    private volatile bool muted;
    public float Master { get => master; set => master = Gain(value); }
    public float Music { get => music; set => music = Gain(value); }
    public float Effects { get => effects; set => effects = Gain(value); }
    public bool Muted { get => muted; set => muted = value; }

    private static float Gain(float value) => value is >= 0 and <= 1 ? value :
        throw new ArgumentOutOfRangeException(nameof(value), "Use a volume from 0 to 1.");
}

// One producer and one consumer. Positions count stereo frames on an absolute output timeline.
// A missing block costs time, not latency: the callback advances even when it supplies silence.
internal sealed class MusicStream : IDisposable
{
    private const int Capacity = 16384;
    private readonly float[] ring = new float[Capacity * 2];
    private readonly SampleReader reader;
    private readonly bool realtime;
    private long read, written;
    private volatile bool finished, stopped, failed;
    internal Task Completion { get; } = Task.CompletedTask;
    internal long BufferedFrames => Volatile.Read(ref written) - Volatile.Read(ref read);

    internal MusicStream(SoundAsset asset, bool realtime)
    {
        reader = new(asset);
        this.realtime = realtime;
        try
        {
            Fill(); // Prime before publishing to the callback. No mixer lock held here.
            // Keep decoder IO and the entire refill loop off both the device thread and the pool.
            // Completion includes the finally block: a decoder slot is not free until disposal.
            if (realtime)
                Completion = Task.Factory.StartNew(Produce, CancellationToken.None,
                    TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        catch { reader.Dispose(); throw; }
    }

    private bool Fill()
    {
        int offset = (int)(written % Capacity);
        long available = Volatile.Read(ref read) + Capacity - written;
        int count = (int)Math.Min(available, Math.Min(2048, Capacity - offset));
        if (count <= 0) return false;
        int frames = reader.Read(ring.AsSpan(offset * 2, count * 2)) / 2;
        Volatile.Write(ref written, written + frames);
        if (frames < count) finished = true;
        return true;
    }

    private void Produce()
    {
        try
        {
            while (!stopped && !finished)
                if (!Fill()) Thread.Sleep(5);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { failed = finished = true; }
        finally { reader.Dispose(); }
    }

    internal bool Next(out float left, out float right)
    {
        if (!realtime && read == written && !finished) Fill();
        bool ready = read < Volatile.Read(ref written);
        int offset = (int)(read % Capacity) * 2;
        left = ready ? ring[offset] : 0;
        right = ready ? ring[offset + 1] : 0;
        Volatile.Write(ref read, read + 1);
        return ready || finished && !failed;
    }

    public void Dispose()
    {
        stopped = true;
        if (!realtime) reader.Dispose();
    }
}

/// <summary>Shared stereo 48 kHz renderer. Only the producer performs IO in device mode.</summary>
internal sealed class SoundMixer : IDisposable
{
    internal const int Limit = 16;
    private const int MusicLimit = 8;
    private readonly List<ReadOnlyMemory<float>> voices = new(Limit);
    private readonly Dictionary<string, float[]> clips = [];
    private readonly IReadOnlyDictionary<string, SoundAsset> music;
    private readonly bool realtime;
    private readonly List<Layer> layers = new(MusicLimit);
    private readonly Queue<Task> closing = new(MusicLimit);
    private int elapsed, duration;
    private VolumeRamp master, background, effects;
    private bool started;

    // Advance once per stereo frame. Derive each gain from the endpoints so rounding
    // cannot accumulate across callbacks or move the final frame of a ramp.
    private struct VolumeRamp
    {
        private const int Length = 480;
        private float start, target, value;
        private int remaining;

        public void Set(float next, bool initial)
        {
            if (initial) value = target = next;
            else if (next != target)
            {
                start = value;
                target = next;
                remaining = Length;
            }
        }

        public float Next()
        {
            if (remaining == 0) return value;
            return value = --remaining == 0 ? target : start + (target - start) * ((Length - remaining) / (float)Length);
        }
    }
    private string? current;
    private volatile bool underrun, paused;
    internal bool Underrun => underrun;
    internal bool Paused { get => paused; set => paused = value; }
    internal AudioLevels Levels { get; set; } = new();
    internal long DroppedEffects { get; private set; }
    internal long ClippedSamples { get; private set; }
    internal float Peak { get; private set; }
    internal string? Current => current;
    internal long BufferedFrames
    {
        get { lock (voices) return layers.Count == 0 ? 0 : layers.Min(layer => layer.Stream.BufferedFrames); }
    }

    private sealed class Layer(string name, MusicStream stream)
    {
        public string Name => name;
        public MusicStream Stream => stream;
        public float Start, Target;
        public float Gain(float t) => Start + (Target - Start) * t;
    }

    internal SoundMixer(IReadOnlyDictionary<string, string> files, bool realtime = false)
    {
        this.realtime = realtime;
        var assets = files as SoundAssets;
        music = assets?.Music ?? new Dictionary<string, SoundAsset>();
        foreach (var (name, path) in files)
        {
            var asset = assets?.Effects[name] ?? new SoundAsset(AudioFile.Open(path, false), 1, false, 0, 0);
            var source = asset.Source;
            long frames = (source.Frames * 48000 + source.Rate - 1) / source.Rate;
            if (frames > 48000 * 600) throw new InvalidDataException("Use streaming music for effects over ten minutes.");
            using var reader = new SampleReader(asset);
            var data = new float[frames * 2];
            reader.Read(data);
            clips.Add(name, data);
        }
    }

    private float Progress => elapsed == duration ? 1f : elapsed / (float)duration;

    // Called by the game thread. Retarget every active layer at its current gain, so even
    // a third song midway through a crossfade starts from the existing sum.
    internal void SetMusic(string? name)
    {
        if (name == current) return;
        SoundAsset? next = null;
        if (name != null && !music.TryGetValue(name, out next))
            throw new InvalidDataException($"Unknown music '{name}'.");
        int fade = next?.FadeFrames ?? music[current!].FadeFrames;
        Task? waitForSlot = null;
        lock (voices)
        {
            var active = layers.Find(layer => layer.Name == name);
            if (active != null || next == null)
            {
                Retarget(active);
                return;
            }
            if (layers.Count == MusicLimit)
            {
                float t = Progress;
                int quietest = 0;
                for (int i = 1; i < layers.Count; ++i)
                    if (layers[i].Gain(t) < layers[quietest].Gain(t)) quietest = i;
                RemoveLayer(quietest);
            }
            // A stopped producer still owns its decoder until its finally block runs.
            if (layers.Count + closing.Count == MusicLimit) waitForSlot = closing.Dequeue();
        }
        // Only the game thread waits for a decoder slot, never the audio callback.
        waitForSlot?.GetAwaiter().GetResult();
        var incoming = new Layer(name!, new MusicStream(next, realtime));
        lock (voices)
        {
            layers.Add(incoming);
            Retarget(incoming);
        }

        void Retarget(Layer? target)
        {
            float t = Progress;
            foreach (var layer in layers)
            {
                layer.Start = layer.Gain(t);
                layer.Target = layer == target ? 1 : 0;
            }
            current = name;
            duration = fade;
            elapsed = 0;
            if (fade == 0) Retire();
        }
    }

    private void Retire()
    {
        for (int i = layers.Count - 1; i >= 0; --i)
            if (layers[i].Target == 0) RemoveLayer(i);
    }

    private void RemoveLayer(int index)
    {
        var stream = layers[index].Stream;
        layers.RemoveAt(index);
        stream.Dispose();
        if (!stream.Completion.IsCompleted) closing.Enqueue(stream.Completion);
    }

    internal void Play(string name) => Add(clips[name]);

    internal void Add(float[] samples)
    {
        lock (voices)
        {
            if (Levels.Muted || Levels.Master == 0 || Levels.Effects == 0) return;
            if (voices.Count == Limit)
            {
                voices.RemoveAt(0);
                DroppedEffects++;
            }
            voices.Add(samples);
        }
    }

    internal void ClearEffects()
    {
        lock (voices) voices.Clear();
    }

    internal void Mix(Span<float> samples)
    {
        if ((samples.Length & 1) != 0) throw new ArgumentException("Expected whole stereo frames.");
        samples.Clear();
        if (paused || samples.IsEmpty) return;
        lock (voices)
        {
            for (int i = voices.Count - 1; i >= 0; --i)
            {
                var voice = voices[i];
                int size = Math.Min(voice.Length, samples.Length);
                for (int j = 0; j < size; ++j) samples[j] += voice.Span[j];
                if (size == voice.Length) voices.RemoveAt(i);
                else voices[i] = voice[size..];
            }
            var levels = Levels;
            master.Set(levels.Muted ? 0 : levels.Master, !started);
            background.Set(levels.Music, !started);
            effects.Set(levels.Effects, !started);
            started = true;
            for (int i = 0; i < samples.Length; i += 2)
            {
                float left = 0, right = 0, t = Progress;
                foreach (var layer in layers)
                {
                    if (!layer.Stream.Next(out float l, out float r)) underrun = true;
                    float gain = layer.Gain(t);
                    left += l * gain;
                    right += r * gain;
                }
                float gainAll = master.Next(), bg = background.Next(), fx = effects.Next();
                samples[i] = Clip((samples[i] * fx + left * bg) * gainAll);
                samples[i + 1] = Clip((samples[i + 1] * fx + right * bg) * gainAll);
                if (elapsed < duration && ++elapsed == duration) Retire();
            }
        }
    }

    private float Clip(float sample)
    {
        Peak = Math.Max(Peak, Math.Abs(sample));
        if (Math.Abs(sample) > 1) ClippedSamples++;
        return Math.Clamp(sample, -1, 1);
    }

    public void Dispose()
    {
        lock (voices)
        {
            while (layers.Count > 0) RemoveLayer(layers.Count - 1);
            voices.Clear();
        }
        while (closing.TryDequeue(out var task)) task.GetAwaiter().GetResult();
    }
}
