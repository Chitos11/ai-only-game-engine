using System.Text.Json.Serialization;

namespace Engine.Core;

/// <summary>A snapshot-friendly game clock. Advance once per input, including during a pause.</summary>
public sealed class GameClock
{
    public long Tick { get; private set; }
    public long UnscaledTick { get; private set; }
    [ComponentRange(0, int.MaxValue)]
    public int FrozenTicks { get; private set; }
    [ComponentRange(0, 99)]
    public int Fraction { get; private set; }
    [ComponentRange(0, 1000)]
    public int ScalePercent
    {
        get;
        set => field = value is >= 0 and <= 1000 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    [JsonConstructor]
    public GameClock(long tick = 0, long unscaledTick = 0, int frozenTicks = 0, int fraction = 0, int scalePercent = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tick);
        ArgumentOutOfRangeException.ThrowIfNegative(unscaledTick);
        ArgumentOutOfRangeException.ThrowIfNegative(frozenTicks);
        ArgumentOutOfRangeException.ThrowIfNegative(fraction);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(fraction, 99);
        (Tick, UnscaledTick, FrozenTicks, Fraction, ScalePercent) =
            (tick, unscaledTick, frozenTicks, fraction, scalePercent);
    }

    public void Freeze(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        FrozenTicks = Math.Max(FrozenTicks, ticks);
    }

    public int Advance()
    {
        int units = Fraction + (FrozenTicks > 0 ? 0 : ScalePercent);
        int steps = units / 100;
        // Check both sums before publishing either one.
        (Tick, UnscaledTick) = (checked(Tick + steps), checked(UnscaledTick + 1));
        if (FrozenTicks > 0) FrozenTicks--;
        Fraction = units % 100;
        return steps;
    }
}
