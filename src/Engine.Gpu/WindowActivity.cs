using Engine.Core;

namespace Engine.Gpu;

/// <summary>Why the SDL window could not advance the simulation normally.</summary>
public enum ResumeReason { Inactive, Stalled }

// UTC can span a system sleep even where the frame stopwatch cannot.
// Keep notifications pending through zero-step frames, but never through a Step.
internal sealed class WindowActivity(int tickRate, Action<TimeSpan, ResumeReason> resumed)
{
    static readonly TimeSpan StallThreshold = TimeSpan.FromSeconds(5);
    DateTime? previous, left;
    TimeSpan? pending;
    ResumeReason reason;
    int? skipped;

    public void Leave(DateTime utc)
    {
        left ??= utc;
        previous = null;
    }

    public void Frame(DateTime utc, bool active)
    {
        if (!active)
        {
            Leave(utc);
            return;
        }
        if (left is { } since)
        {
            Accumulate(utc < since ? TimeSpan.Zero : utc - since, ResumeReason.Inactive);
            left = null;
        }
        else if (previous is { } last && utc - last >= StallThreshold)
            Accumulate(utc - last - FixedStepClock.MaxFrameTime, ResumeReason.Stalled);
        previous = utc;
    }

    void Accumulate(TimeSpan elapsed, ResumeReason cause)
    {
        // Two pauses may end before a low-rate game gets an input.
        if (pending == null || cause == ResumeReason.Inactive) reason = cause;
        pending = pending.GetValueOrDefault() + elapsed;
    }

    // Discard reload and redraw time without forgetting an ongoing loss of focus.
    public void Edited() => previous = null;

    // Sum first so splitting an inactive step never loses a fraction of a second.
    public void Skip(int ticks) => skipped = skipped.GetValueOrDefault() + ticks;

    public void Dispatch()
    {
        if (skipped is int ticks)
        {
            skipped = null;
            resumed(TimeSpan.FromTicks((long)ticks * TimeSpan.TicksPerSecond / tickRate), ResumeReason.Inactive);
        }
        else if (pending is TimeSpan duration)
        {
            pending = null;
            resumed(duration, reason);
        }
    }
}
