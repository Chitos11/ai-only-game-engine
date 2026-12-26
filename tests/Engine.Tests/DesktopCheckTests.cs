using DesktopCheck;

namespace Engine.Tests;

public class DesktopCheckTests
{
    [Fact]
    public void SmallSamplesDoNotLoseTheSlowestFrame()
    {
        Assert.Null(Stats.Of([]));
        Assert.Equal(new Stats(2.5, 91, 91, 91), Stats.Of([2, 1, 91, 3]));
    }

    [Theory]
    [InlineData("single", 16.7, true)]
    [InlineData("alternating", 16.71, false)]
    [InlineData("Relay", 8.3, true)]
    [InlineData("Sunpost", 8.31, false)]
    [InlineData("Skyway", 8.3, true)]
    [InlineData("alpha", 1, null)]
    [InlineData("gradient", 100, null)]
    public void ImmediateTargetsAndMemoryAreIndependent(string scene, double p99, bool? expected)
    {
        var first = new Trial(scene, "sdl", 1, false) { Vsync = false, EndBytes = 100 };
        var second = new Trial(scene, "sdl", 2, false)
            { Vsync = false, IntervalMs = new(1, 1, p99, 100), EndBytes = 110 };
        second.Grade(true, first);
        Assert.Equal(expected, second.Pass);
        Assert.Equal(expected.HasValue ? true : (bool?)null, second.MemoryPass);
        var growth = second with { EndBytes = 111 };
        growth.Grade(true, first);
        Assert.Equal(expected.HasValue ? false : (bool?)null, growth.MemoryPass);
    }

    [Fact]
    public void OnlyValidReferenceRunsAreGraded()
    {
        var first = new Trial("Skyway", "sdl", 1, true) { Vsync = true, Frames = 100, Missed = 1 };
        first.Grade(true, null);
        Assert.True(first.Pass);
        Assert.Null(first.MemoryPass);
        var second = first with { Round = 2, Missed = 2 };
        second.Grade(true, first);
        Assert.False(second.Pass);
        second.Grade(false, first);
        Assert.Null(second.Pass);
        Assert.Null(second.MemoryPass);
        second.Reason = "covered";
        second.Grade(true, first);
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
        Assert.Equal(expected, Hardware.Matches(cpu, gpu, "1920x1080", hz));
        Assert.False(Hardware.Matches(cpu, gpu, "2560x1440", hz));
        Assert.True(Hardware.IsSoftware("Microsoft Basic Render Driver"));
        Assert.True(Hardware.IsSoftware("llvmpipe (LLVM)"));
    }
}
