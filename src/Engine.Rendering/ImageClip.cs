using System.Globalization;

namespace Engine.Rendering;

public sealed record ImageGrid(int Width, int Height, int Columns, int Rows)
{
    public const int MaxCells = 4096;
    public int Count => Columns * Rows;

    public bool IsCell(string name) =>
        int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int n) &&
        n < Count && name == n.ToString(CultureInfo.InvariantCulture);

    public ImageRegion Cell(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
        return new(index % Columns * Width, index / Columns * Height, Width, Height);
    }
}

public readonly record struct ClipFrame(string Region, ImageRegion Source, int Duration, long StartUnits);

/// <summary>Immutable timeline in units of 1/fps. The caller owns the start tick.</summary>
public sealed class ImageClip
{
    private readonly ClipFrame[] frames;
    public int Fps { get; }
    public bool Loop { get; }
    public long LengthUnits { get; }
    public int Count => frames.Length;
    public ClipFrame this[int index] => frames[index];

    public ImageClip(int fps, bool loop, IReadOnlyList<(string Region, ImageRegion Source, int Duration)> items)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(fps);
        if (items.Count == 0) throw new ArgumentException("Expected at least one frame.", nameof(items));
        Fps = fps;
        Loop = loop;
        frames = new ClipFrame[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var (region, source, duration) = items[i];
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(duration);
            frames[i] = new(region, source, duration, LengthUnits);
            LengthUnits += duration;
        }
    }

    private Int128 Units(long elapsedTicks, int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(elapsedTicks);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        return (Int128)elapsedTicks * Fps / tickRate;
    }

    public bool Finished(long elapsedTicks, int tickRate) => Units(elapsedTicks, tickRate) >= LengthUnits && !Loop;

    public int IndexAt(long elapsedTicks, int tickRate)
    {
        var units = Units(elapsedTicks, tickRate);
        if (units >= LengthUnits)
        {
            if (!Loop) return Count - 1;
            units %= LengthUnits;
        }
        // Last frame whose exact start has been reached. Never repeat rounded tick counts.
        int lo = 0, hi = Count;
        while (lo + 1 < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (frames[mid].StartUnits <= units) lo = mid;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>First tick reaching a frame in the first pass. Count gives the end boundary.</summary>
    public Int128 StartTick(int index, int tickRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tickRate);
        long units = index == Count ? LengthUnits : frames[index].StartUnits;
        return ((Int128)units * tickRate + Fps - 1) / Fps;
    }
}
