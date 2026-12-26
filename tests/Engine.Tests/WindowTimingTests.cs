using Engine.Core;
using Starter;

namespace Engine.Tests;

public class WindowTimingTests
{
    [Theory]
    [InlineData(30)]
    [InlineData(60)]
    [InlineData(144)]
    [InlineData(240)]
    public void DisplayRateAndStallsOnlyAffectTheFractionBetweenTicks(int rate)
    {
        var scene = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "starter", "level.json"));
        var game = new Demo(scene);
        var reference = new Demo(scene);
        var clock = new FixedStepClock(game.TickRate);
        long total = 0;
        void Frame(long ticks)
        {
            total += Math.Min(ticks, TimeSpan.TicksPerSecond / 4);
            int count = clock.AdvanceFrame(TimeSpan.FromTicks(ticks));
            for (int step = 0; step < count; step++) game.Step(new Input(true));
            long scaled = total * game.TickRate;
            while (reference.Tick < scaled / TimeSpan.TicksPerSecond) reference.Step(new Input(true));
            Assert.Equal(reference.Tick, game.Tick);
            Assert.Equal(reference.X, game.X);
            Assert.Equal(scaled % TimeSpan.TicksPerSecond / (double)TimeSpan.TicksPerSecond, clock.Fraction);
            Assert.InRange(clock.Fraction, 0, Math.BitDecrement(1.0));
        }
        for (int i = 1; i <= rate; ++i)
        {
            Frame((long)i * TimeSpan.TicksPerSecond / rate - (long)(i - 1) * TimeSpan.TicksPerSecond / rate);
            if (i == rate / 3) Frame(TimeSpan.TicksPerSecond / 10);
            if (i == rate / 2) Frame(TimeSpan.TicksPerSecond);
        }
        Assert.Equal(game.TickRate * 135 / 100, game.Tick);
        Assert.Equal(reference.StateHash(), game.StateHash());
        clock.Reset();
        Assert.Equal(0, clock.Fraction);
    }
}
