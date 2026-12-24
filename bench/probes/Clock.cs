using Engine.Core;

namespace Pilot;

public class Clock
{
    private static void Check(params int[] rates)
    {
        var time = new GameTime();
        long total = 0, inputs = 0;
        foreach (int rate in rates)
        {
            time.ScalePercent = rate;
            if (inputs == 1)
            {
                time.Freeze(1);
                Assert.Equal(0, time.Advance());
                Assert.Equal(++inputs, time.UnscaledTick);
                Assert.Equal(total / 100, time.Tick);
            }
            Assert.Equal((total + rate) / 100 - total / 100, (long)time.Advance());
            total += rate;
            Assert.Equal(++inputs, time.UnscaledTick);
            Assert.Equal(total / 100, time.Tick);
        }
    }

    [Fact]
    public void slow()
    {
        Check(75, 75, 75, 75);
        Check(33, 90, 0, 77, 50);
    }

    [Fact]
    public void fast()
    {
        Check(150, 150, 150, 150);
        Check(249, 101, 250, 1000);
    }

    [Fact]
    public void boundaries()
    {
        Check(0, 0, 1000, 100);
        var time = new GameTime();
        Assert.Throws<ArgumentOutOfRangeException>(() => time.ScalePercent = 1001);
        Assert.Throws<ArgumentOutOfRangeException>(() => time.ScalePercent = -1);
    }
}
