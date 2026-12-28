using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>Store this value in a writable field. Queries are relative to a caller-supplied tick.</summary>
public readonly struct TickTimer
{
    public long StartTick { get; }
    public long Duration { get; }
    public bool Repeat { get; }
    public long? PausedAt { get; }
    public long Consumed { get; }
    [JsonIgnore] public bool Started => Duration != 0;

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

    internal long Elapsed(long now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(now);
        return Math.Max(0, (PausedAt ?? now) - StartTick);
    }

    private long Phase(long now)
    {
        long elapsed = Elapsed(now);
        return Repeat ? elapsed % Duration : Math.Min(elapsed, Duration);
    }

    public bool IsFinished(long now) => Started && !Repeat && Elapsed(now) >= Duration;
    public long Remaining(long now) => Duration - Phase(now);
    public double Progress(long now) => Started ? (double)Phase(now) / Duration : 0;
}

/// <summary>Require writable storage so calls on a property or a returned copy cannot lose changes.</summary>
public static class TickTimerExtensions
{
    public static void Start(this ref TickTimer timer, long now, long duration, bool repeat = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(duration);
        timer = new(now, duration, repeat);
    }

    public static void Restart(this ref TickTimer timer, long now) => timer.Start(now, timer.Duration, timer.Repeat);

    public static void Pause(this ref TickTimer timer, long now)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(now, timer.StartTick);
        if (timer.Started && !timer.PausedAt.HasValue)
            timer = new(timer.StartTick, timer.Duration, timer.Repeat, now, timer.Consumed);
    }

    public static void Resume(this ref TickTimer timer, long now)
    {
        if (timer.PausedAt is not long pause) return;
        ArgumentOutOfRangeException.ThrowIfLessThan(now, pause);
        timer = new(checked(timer.StartTick + (now - pause)), timer.Duration, timer.Repeat, null, timer.Consumed);
    }

    /// <summary>Claim all completions since the previous call. Never form a potentially overflowing next deadline.</summary>
    public static long Consume(this ref TickTimer timer, long now)
    {
        if (!timer.Started) return 0;
        long periods = timer.Elapsed(now) / timer.Duration;
        if (!timer.Repeat) periods = Math.Min(periods, 1);
        if (periods <= timer.Consumed) return 0;
        long count = periods - timer.Consumed;
        timer = new(timer.StartTick, timer.Duration, timer.Repeat, timer.PausedAt, periods);
        return count;
    }

    public static bool JustFinished(this ref TickTimer timer, long now) => timer.Consume(now) != 0;
}
