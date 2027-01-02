namespace Wickwharf;

internal sealed record Timing(int Frames, double MedianMs, double P95Ms, double CpuMs);

internal sealed class FrameMeter
{
    readonly double[] intervals = new double[600];
    double warmUntil, previous, cpu;
    int count;

    public void Reset()
    {
        warmUntil = previous = cpu = 0;
        count = 0;
    }

    // Use only complete intervals inside the ten seconds following warmup.
    public bool Frame(double now, double drawCpu)
    {
        if (warmUntil == 0) warmUntil = now + 2000;
        if (now < warmUntil) return false;
        if (previous != 0 && now <= warmUntil + 10000)
        {
            intervals[count++] = now - previous;
            cpu += drawCpu;
        }
        previous = now;
        return count == intervals.Length || now >= warmUntil + 10000;
    }

    public Timing Result()
    {
        if (count == 0) throw new InvalidDataException("측정 구간에 표시된 프레임 간격이 없습니다.");
        Array.Sort(intervals, 0, count);
        double median = (intervals[(count-1)/2] + intervals[count/2]) / 2;
        return new(count, median, intervals[(int)Math.Ceiling(count*.95)-1], cpu/count);
    }
}
