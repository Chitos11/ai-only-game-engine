using DesktopCheck;

namespace Engine.Tests;

public class DesktopCheckTests
{
    [Fact]
    public void TenSecondMemoryTrialFitsInTheFinalTwentySeconds()
    {
        int duration = new MemoryTrial("alternating").DurationMs;
        Assert.False(Segment.OutOfTime(160_000, duration));
        Assert.False(Segment.OutOfTime(164_999, duration));
        Assert.True(Segment.OutOfTime(165_000, duration));
        Assert.True(Segment.OutOfTime(165_000, 0));
        Assert.True(Segment.OutOfTime(160_000, 15_000));
    }

    [Fact]
    public void ForcedVsyncCannotPassAnImmediateRelayTrial()
    {
        var trial = new Trial("Relay", "sdl", 1, false)
            { Vsync = true, Frames = 200, Missed = 0, IntervalMs = new(4, 4, 4, 4) };
        trial.Grade(true);
        Assert.Null(trial.Pass);
        Assert.Equal("Requested present mode unavailable", trial.PassReason);
        Assert.Equal(200, trial.Frames);
    }

    [Fact]
    public void ShuffledRoundsNeverDecideMemoryGrowth()
    {
        var first = new Trial("Skyway", "sdl", 1, true) { Vsync = true, EndBytes = 262 };
        var second = first with { Round = 2, EndBytes = 350, Frames = 100, Missed = 0 };
        second.Grade(true);
        Assert.True(second.Pass);
        Assert.Null(second.MemoryPass);
    }

    [Theory]
    [InlineData(110, true)]
    [InlineData(111, false)]
    public void MemoryUsesMediansOfThirdAndLastSecondInOneWindow(int end, bool expected)
    {
        var run = new MemoryTrial("Skyway") { Vsync = false };
        foreach (int ms in new[] { 0, 100, 1999, 3000, 5000, 8999, 10000, 10001 })
            run.Record(ms, 800);
        run.Record(2000, 100);
        run.Record(2500, 900);
        run.Record(2999, 100);
        run.Record(9000, end);
        run.Record(9500, 10);
        run.Record(9999, end);
        run.Finish();
        run.Grade(true);
        Assert.Equal(100d, run.InitialBytes);
        Assert.Equal((double)end, run.FinalBytes);
        Assert.Equal(expected, run.MemoryPass);
        run.Grade(false);
        Assert.Null(run.MemoryPass);
        run.Vsync = true;
        run.Grade(true);
        Assert.Null(run.MemoryPass);
        Assert.True(run.Unsupported);
        run.Vsync = false;
        run.Reason = "covered";
        run.Grade(true);
        Assert.Null(run.MemoryPass);
    }

    [Fact]
    public void MissingMemoryWindowCannotBeGraded()
    {
        var run = new MemoryTrial("alternating") { Vsync = false };
        run.Record(2050, 100);
        run.Finish();
        run.Grade(true);
        Assert.False(run.Valid);
        Assert.Null(run.FinalBytes);
        Assert.Null(run.MemoryPass);
        Assert.NotNull(run.PassReason);
    }

    [Theory]
    [InlineData(false, false, true, 2)]
    [InlineData(false, false, false, 2)]
    [InlineData(true, false, false, 1)]
    [InlineData(false, true, false, 0)]
    public void RetryOnceUnlessUnsupportedOrOutOfTime(bool unsupported, bool expired, bool recovered, int expected)
    {
        int calls = 0;
        var trial = Segment.Collect(() => new Trial("Relay", "sdl", 1, false), t =>
        {
            calls++;
            t.Vsync = unsupported;
            if (!unsupported && (calls == 1 || !recovered)) t.Reason = "covered";
        }, () => expired);
        Assert.Equal(expected, calls);
        Assert.Equal(recovered, trial.Valid);
        Assert.Equal(unsupported, trial.Unsupported);
        Assert.Equal(calls == 2, trial.Retried);
        Assert.Equal(calls == 2 ? "covered" : null, trial.RetryReason);
        if (expired) Assert.Equal("Not measured", trial.Reason);
    }

    [Fact]
    public void SmallSamplesDoNotLoseTheSlowestFrame()
    {
        Assert.Null(Stats.Of([]));
        Assert.Equal(new Stats(2.5, 91, 91, 91), Stats.Of([2, 1, 91, 3]));
    }

    [Theory]
    [InlineData("single", 16.7, true)]
    [InlineData("alternating", 16.71, false)]
    [InlineData("cycle64", 16.7, true)]
    [InlineData("cycle64", 16.71, false)]
    [InlineData("Relay", 8.3, true)]
    [InlineData("Sunpost", 8.31, false)]
    [InlineData("Skyway", 8.3, true)]
    [InlineData("alpha", 1, null)]
    [InlineData("gradient", 100, null)]
    public void ImmediateTargetsAndMemoryAreIndependent(string scene, double p99, bool? expected)
    {
        var first = new Trial(scene, "sdl", 1, false)
            { Vsync = false, IntervalMs = new(1, 1, p99, 100), EndBytes = 100 };
        first.Grade(true);
        Assert.Equal(expected, first.Pass);
        var second = first with { Round = 2, EndBytes = 110 };
        second.Grade(true);
        Assert.Equal(expected, second.Pass);
        Assert.Null(second.MemoryPass);
        var growth = second with { EndBytes = 111 };
        growth.Grade(true);
        Assert.Equal(expected, growth.Pass);
        Assert.Null(growth.MemoryPass);
    }

    [Fact]
    public void OnlyValidReferenceRunsAreGraded()
    {
        var first = new Trial("Skyway", "sdl", 1, true) { Vsync = true, Frames = 100, Missed = 1 };
        first.Grade(true);
        Assert.True(first.Pass);
        Assert.Null(first.MemoryPass);
        var second = first with { Round = 2, Missed = 2 };
        second.Grade(true);
        Assert.False(second.Pass);
        second.Grade(false);
        Assert.Null(second.Pass);
        Assert.Null(second.MemoryPass);
        second.Reason = "covered";
        second.Grade(true);
        Assert.Null(second.Pass);
        Assert.Null(second.MemoryPass);
    }

    [Theory]
    [InlineData("i7-10700", "NVIDIA GeForce RTX 3070", 239.76, true)]
    [InlineData("i7-10700K", "NVIDIA GeForce RTX 3070", 240, false)]
    [InlineData("i7-10700", "NVIDIA GeForce RTX 3070 Ti", 240, false)]
    [InlineData("i7-10700", "NVIDIA GeForce RTX 3070", 144, false)]
    public void MatchesOnlyTheReferenceModel(string cpu, string gpu, double hz, bool expected)
    {
        Assert.Equal(expected, Hardware.Matches(cpu, gpu, "1920x1080", "1920x1080", hz));
        Assert.Equal(expected, Hardware.Matches(cpu, gpu, "2560x1440", "1920x1080", hz));
        Assert.False(Hardware.Matches(cpu, gpu, "1919x1080", "1920x1080", hz));
        Assert.False(Hardware.Matches(cpu, gpu, "2560x1079", "1920x1080", hz));
        Assert.False(Hardware.Matches(cpu, gpu, "2560x1440", "2560x1440", hz));
        Assert.False(Hardware.Matches(cpu, gpu, null, "1920x1080", hz));
        Assert.False(Hardware.Matches(cpu, gpu, "1920x1080", null, hz));
        Assert.True(Hardware.IsSoftware("Microsoft Basic Render Driver"));
        Assert.True(Hardware.IsSoftware("llvmpipe (LLVM)"));
    }
}
