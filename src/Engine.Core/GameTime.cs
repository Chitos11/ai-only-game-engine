namespace Engine.Core;

/// <summary>Call once per input tick. Advance returns the number of scaled simulation steps to run.</summary>
public sealed class GameTime
{
    private int _fraction;
    public long Tick { get; private set; }
    public long UnscaledTick { get; private set; }
    public int FrozenTicks { get; private set; }
    public int ScalePercent
    {
        get;
        set => field = value is >= 0 and <= 1000 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    } = 100;

    public void Freeze(int ticks)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(ticks);
        FrozenTicks = Math.Max(FrozenTicks, ticks);
    }

    public int Advance()
    {
        UnscaledTick++;
        if (FrozenTicks > 0)
        {
            FrozenTicks--;
            return 0;
        }
        _fraction += ScalePercent;
        int steps = _fraction / 100;
        _fraction %= 100;
        Tick += steps;
        return steps;
    }
}
