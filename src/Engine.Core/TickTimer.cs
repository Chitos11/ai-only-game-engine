using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>Store this value in a writable field. Queries are relative to a caller-supplied tick.</summary>
public struct TickTimer
{
    public long StartTick { get; private set; }
    public long Duration { get; private set; }
    public bool Repeat { get; private set; }
    public long? PausedAt { get; private set; }
    public long Consumed { get; private set; }
    [JsonIgnore] public readonly bool Started => Duration != 0;

    [JsonConstructor]
    public TickTimer(long startTick, long duration, bool repeat = false, long? pausedAt = null, long consumed = 0)
    {
        if (duration == 0 && startTick == 0 && !repeat && pausedAt == null && consumed == 0) return;
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(duration);
        _ = checked(startTick + duration);
        ArgumentOutOfRangeException.ThrowIfNegative(consumed);
        if (pausedAt < startTick || (!repeat && consumed > 1) ||
            consumed > ((pausedAt ?? long.MaxValue) - startTick) / duration)
            throw new ArgumentException("Inconsistent timer pause or consumed count.");
        (StartTick, Duration, Repeat, PausedAt, Consumed) = (startTick, duration, repeat, pausedAt, consumed);
    }

    /// <summary>Round once when constructing a duration. Positive half ticks round up.</summary>
    public static long FromSeconds(decimal seconds, int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(seconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        return (long)decimal.Round(seconds * tickRate, MidpointRounding.AwayFromZero);
    }

    public void Start(long now, long duration, bool repeat = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(duration);
        this = new(now, duration, repeat);
    }

    public void Restart(long now) => Start(now, Duration, Repeat);

    public void Pause(long now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(now, StartTick);
        if (Started && !PausedAt.HasValue)
            this = new(StartTick, Duration, Repeat, now, Consumed);
    }

    public void Resume(long now)
    {
        if (PausedAt is not long pause) return;
        ArgumentOutOfRangeException.ThrowIfLessThan(now, pause);
        this = new(checked(StartTick + (now - pause)), Duration, Repeat, null, Consumed);
    }

    private readonly long Elapsed(long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        return Math.Max(0, (PausedAt ?? now) - StartTick);
    }

    private readonly long Phase(long now)
    {
        long elapsed = Elapsed(now);
        return Repeat ? elapsed % Duration : Math.Min(elapsed, Duration);
    }

    public readonly bool IsFinished(long now) => Started && !Repeat && Elapsed(now) >= Duration;
    public readonly long Remaining(long now) => Duration - Phase(now);
    public readonly double Progress(long now) => Started ? (double)Phase(now) / Duration : 0;

    /// <summary>Claim all completions since the previous call. Never form a potentially overflowing next deadline.</summary>
    public long Consume(long now)
    {
        if (!Started) return 0;
        long periods = Elapsed(now) / Duration;
        if (!Repeat) periods = Math.Min(periods, 1);
        if (periods <= Consumed) return 0;
        long count = periods - Consumed;
        Consumed = periods;
        return count;
    }

    public bool JustFinished(long now) => Consume(now) != 0;
}
