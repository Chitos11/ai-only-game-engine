namespace Engine.TwoD;

public readonly record struct SpriteFrame(int Sprite, int Duration = 1, string? Marker = null);

/// <summary>Durations are multiples of one source frame. Omit loopStart to play once.</summary>
public sealed class AnimationClip2D
{
    private readonly SpriteFrame[] _frames;
    public int FramesPerSecond { get; }
    public int? LoopStart { get; }
    public int Count => _frames.Length;
    public SpriteFrame this[int index] => _frames[index];

    public AnimationClip2D(int framesPerSecond, ReadOnlySpan<SpriteFrame> frames, int? loopStart = null)
    {
        if (framesPerSecond is < 1 or > 1000) throw new ArgumentOutOfRangeException(nameof(framesPerSecond));
        if (frames.IsEmpty) throw new ArgumentException("An animation needs at least one frame.");
        if (loopStart < 0 || loopStart >= frames.Length) throw new ArgumentOutOfRangeException(nameof(loopStart));
        foreach (var frame in frames)
            if (frame.Sprite < 0 || frame.Duration is <= 0 or > 1_000_000)
                throw new ArgumentException("Invalid sprite index or frame duration.");
        _frames = frames.ToArray();
        FramesPerSecond = framesPerSecond;
        LoopStart = loopStart;
    }
}

/// <summary>Fixed-tick animation. Entry markers fire synchronously, including frame zero on Play.</summary>
public sealed class Animator2D
{
    private readonly long _units;
    private long _elapsed;
    private int _revision;
    public AnimationClip2D? Clip { get; private set; }
    public int Index { get; private set; }
    public int Sprite => Clip?[Index].Sprite ?? throw new InvalidOperationException("No clip selected.");
    public bool Playing { get; private set; }
    public bool Finished { get; private set; }
    public int SpeedPercent
    {
        get;
        set => field = value is >= 0 and <= 1000 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = 100;
    public event Action<string>? Marker;
    public event Action? Completed;

    public Animator2D(int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        _units = tickRate * 100L;
    }

    public void Play(AnimationClip2D clip)
    {
        ArgumentNullException.ThrowIfNull(clip);
        _revision++;
        Clip = clip;
        Index = 0;
        _elapsed = 0;
        Playing = true;
        Finished = false;
        if (clip[0].Marker is { } mark) Marker?.Invoke(mark);
    }

    public void Stop()
    {
        _revision++;
        Playing = false;
    }

    public void Advance()
    {
        if (!Playing || Clip is not { } clip) return;
        int revision = _revision;
        _elapsed += clip.FramesPerSecond * SpeedPercent;
        while (revision == _revision && _elapsed >= _units * clip[Index].Duration)
        {
            _elapsed -= _units * clip[Index].Duration;
            if (Index + 1 < clip.Count) Index++;
            else if (clip.LoopStart is int start) Index = start;
            else
            {
                Playing = false;
                Finished = true;
                Completed?.Invoke();
                return;
            }
            if (clip[Index].Marker is { } mark) Marker?.Invoke(mark);
        }
    }
}
