using System.Diagnostics;
using System.Text.Json;
using Engine.Cli;
using Starter;

namespace Engine.Tests;

public sealed partial class MusicTests
{
    string Fixture(string name)
    {
        File.Copy(Path.Combine(AppContext.BaseDirectory, "audio", name), FileName(name));
        return FileName(name);
    }

    SoundProfile<Demo, Input> Profile(object music)
    {
        Wave(FileName("effect.wav"), 48000, 1, 100, (_, _) => 24576);
        return new SoundProfile<Demo, Input>(Write("sounds.json", JsonSerializer.Serialize(new
        {
            format = 1, sounds = new { hit = "effect.wav" }, music
        })), ["hit"], _ => (g, emit) => { if (g.Tick == 2) emit("hit"); })
        {
            Music = g => g.Tick < 2 ? "a" : g.Tick < 4 ? "b" : null
        };
    }

    [Theory]
    [InlineData(44100, 1, false)]
    [InlineData(48000, 2, false)]
    [InlineData(44100, 1, true)]
    [InlineData(48000, 2, true)]
    public void FractionalLoopMatchesNativeFramesForOneHundredWraps(int rate, int channels, bool ogg)
    {
        string file = ogg ? $"probe-{rate}.ogg" : "probe.wav";
        const int length = 1137;
        var native = new float[length * channels];
        if (ogg)
        {
            using var decoder = new NVorbis.VorbisReader(Fixture(file));
            Assert.Equal(length, decoder.TotalSamples);
            Assert.Equal(native.Length, decoder.ReadSamples(native, 0, native.Length));
        }
        else Wave(FileName(file), rate, channels, length, (i, c) =>
        {
            short value = (short)(i < 137 ? -24000 : (i - 137) * 24 + c);
            native[i * channels + c] = value / 32768f;
            return value;
        });
        var profile = Profile(new { a = new { file, loop = true, loopStart = 137 } });
        using var mixer = new SoundMixer(profile.Load());
        mixer.SetMusic("a");
        int Boundary(int n) => (int)(((1137L + n * 1000) * 48000 + rate - 1) / rate);
        if (rate == 44100) Assert.Equal([1238, 2326, 3415, 4503], Enumerable.Range(0, 4).Select(Boundary));
        var result = new float[2 * (Boundary(99) + 4)];
        mixer.Mix(result);
        int Index(int frame) => frame < length ? frame : 137 + (frame - length) % 1000;
        for (int i = 0; i < result.Length / 2; i++)
        {
            long pos = (long)i * rate;
            int left = (int)(pos / 48000);
            for (int c = 0; c < 2; c++)
            {
                float At(int j) => native[Index(j) * channels + c % channels];
                double fraction = (pos % 48000) / 48000d;
                double expected = At(left) * (1 - fraction) + At(left + 1) * fraction;
                Assert.InRange(Math.Abs(expected - result[2 * i + c]), 0, .000002);
            }
        }
    }

    [Theory]
    [InlineData("seeking.ogg", 10281, 137)]
    [InlineData("long-seek.ogg", 150281, 73519)]
    [InlineData("long-seek.ogg", 150281, 142581)]
    public void StreamingVorbisSeeksBackAcrossNativeCacheBoundaries(string file, int length, int start)
    {
        using var decoder = new NVorbis.VorbisReader(Fixture(file));
        var native = new float[length * 2];
        Assert.Equal(native.Length, decoder.ReadSamples(native, 0, native.Length));
        var profile = Profile(new { a = new { file, loop = true, loopStart = start } });
        using var mixer = new SoundMixer(profile.Load());
        mixer.SetMusic("a");
        var actual = new float[length * 6];
        mixer.Mix(actual);
        for (int i = 0; i < actual.Length; i++)
        {
            long position = (i / 2) * 44100L;
            int frame = (int)(position / 48000);
            float At(int j) => native[2 * (j < length ? j : start + (j - length) % (length - start)) + i % 2];
            double value = At(frame) + (At(frame + 1) - At(frame)) * (position % 48000 / 48000d);
            if (Math.Abs(actual[i] - value) > 2e-6)
                Assert.Fail($"Output {i}, source {frame}, got {actual[i]}, expected {value}");
        }
    }

    SoundProfile<Demo, Input> Pair()
    {
        Wave(FileName("a.wav"), 48000, 1, 1000, (i, _) => (short)(i + 8192));
        Wave(FileName("b.wav"), 48000, 2, 1000, (_, _) => 24576);
        return Profile(new { a = new { file = "a.wav", loop = true },
            b = new { file = "b.wav", loop = true, fadeMs = 10 }, c = new { file = "a.wav", fadeMs = 10 } });
    }

    [Fact]
    public void InterruptFadeAtCurrentWeightsAndAdvanceWhileMuted()
    {
        using var mixer = new SoundMixer(Pair().Load());
        float Sample()
        {
            Span<float> pair = stackalloc float[2];
            mixer.Mix(pair);
            return pair[0];
        }
        float A(int i) => (8192 + i % 1000) / 32768f;
        mixer.SetMusic("a");
        Assert.Equal(A(0), Sample());
        mixer.Paused = true;
        Assert.Equal(0, Sample());
        mixer.Paused = false;
        mixer.Levels.Muted = true;
        mixer.Play("hit");
        for (int i = 1; i <= 480; ++i) Assert.Equal(A(i) * (1 - i / 480f), Sample(), 6);
        for (int i = 481; i < 491; ++i) Assert.Equal(0, Sample());
        mixer.SetMusic("a");
        mixer.Levels.Muted = false;
        for (int i = 1; i <= 480; ++i) Assert.Equal(A(i + 490) * (i / 480f), Sample(), 6);
        Assert.Equal(A(971), Sample());
        mixer.SetMusic("b");
        for (int i = 0; i < 240; ++i)
            Assert.InRange(Math.Abs(A(i + 972) * (1 - i / 480f) + .75f * i / 480 - Sample()), 0, 1e-6f);
        mixer.SetMusic("c");
        for (int i = 0; i <= 480; ++i)
            Assert.InRange(Math.Abs((.5f * A(i + 1212) + .375f) * (1 - i / 480f) + A(i) * i / 480 - Sample()), 0, 1e-6f);
        mixer.Levels.Music = .5f;
        mixer.Levels.Master = .5f;
        mixer.Levels.Effects = .25f;
        for (int i = 1; i <= 480; ++i)
        {
            float gain = 1 - .5f * (i / 480f);
            Assert.Equal(A(480 + i) * gain * gain, Sample(), 6);
        }
        mixer.Play("hit");
        Assert.Equal((A(961) * .5f + .75f * .25f) * .5f, Sample(), 5);
        Assert.Throws<ArgumentOutOfRangeException>(() => mixer.Levels.Master = float.NaN);
    }

    [Fact]
    public void ExportMatchesWindowMixerAndIndependentMetrics()
    {
        var profile = Pair();
        var cli = Game(profile);
        var row = Call(cli, 0, "sound", "--ticks", "5", "--out", FileName("a.wav.mix.wav"));
        Call(cli, 0, "sound", "--ticks", "5", "--out", FileName("again.wav"));
        var bytes = File.ReadAllBytes(FileName("a.wav.mix.wav"));
        Assert.Equal(bytes, File.ReadAllBytes(FileName("again.wav")));
        Assert.Equal(3, row["music"]!.AsArray().Count);
        Assert.Equal(2, (int)row["music"]![1]!["tick"]!);
        Assert.Null(row["music"]![2]!["name"]);
        Call(cli, 0, "verify", "--checks", Write("check.json",
            """[{"tick":0,"music":"a"},{"tick":2,"music":"b"},{"tick":4,"music":null}]"""));
        Call(cli, 1, "verify", "--checks", Write("check.json", """[{"tick":2,"music":"a"}]"""));
        var samples = Render(profile, 127, false);
        Assert.Equal(44 + samples.Length * 2, bytes.Length);
        for (int i = 0; i < samples.Length; ++i)
            Assert.Equal((short)Math.Clamp(Math.Round(samples[i] * 32768), -32768, 32767),
                BitConverter.ToInt16(bytes, 44 + i * 2));
        var mix = row["mix"]!;
        Assert.Equal(4800, (int)mix["frames"]!);
        Assert.Equal(200, (int)mix["clippedSamples"]!);
        Assert.Equal(0, (int)mix["droppedEffects"]!);
        Assert.Equal(.75f + .75f * 99 / 480 + (8792 + 99) / 32768f * (1 - 99 / 480f),
            (float)mix["peak"]!, 5);
        Assert.Single(mix["silence"]!.AsArray());
        Assert.Equal(3680, (int)mix["silence"]![0]!["from"]!);
        Assert.Equal(4800, (int)mix["silence"]![0]!["to"]!);
    }

    static float[] Render(SoundProfile<Demo, Input> profile, int block, bool adjust, bool realtime = false)
    {
        using var mixer = new SoundMixer(profile.Load(), realtime);
        var samples = new float[4800 * 2];
        int frame = 0;
        void Until(int end)
        {
            while (frame < end)
            {
                int count = Math.Min(block, end - frame);
                mixer.Mix(samples.AsSpan(frame * 2, count * 2));
                frame += count;
            }
        }
        mixer.SetMusic("a");
        Until(1600);
        mixer.SetMusic("b");
        if (realtime) Assert.True(SpinWait.SpinUntil(() => mixer.BufferedFrames >= 2080, 5000));
        mixer.Play("hit");
        if (adjust)
        {
            Until(1631);
            mixer.Levels.Master = .5f;
            mixer.Levels.Effects = .25f;
            Until(1987);
            mixer.Levels.Music = .75f;
            mixer.SetMusic("c");
            Until(2401);
            mixer.SetMusic("b");
        }
        Until(3200);
        mixer.SetMusic(null);
        Until(4800);
        Assert.False(mixer.Underrun);
        return samples;
    }

    [Fact]
    public void RealtimeWithAvailableDataMatchesTheOfflineMix()
    {
        var profile = Pair();
        var reference = Render(profile, 127, false);
        foreach (int block in new[] { 1, 127, 512, 1024 })
            Assert.Equal(reference, Render(profile, block, false, true));
    }

    [Fact]
    public void BufferBoundariesAreInaudibleAndVoicesAreBounded()
    {
        var profile = Pair();
        var reference = Render(profile, 1, true);
        foreach (int block in new[] { 127, 512, 1024 }) Assert.Equal(reference, Render(profile, block, true));
        using var mixer = new SoundMixer(profile.Load());
        for (int i = 0; i < 20; i++) mixer.Play("hit");
        Assert.Equal(4, mixer.DroppedEffects);
    }

    [Fact]
    public void LongVorbisStaysStreamingAndDeviceMixDoesNotAllocate()
    {
        Fixture("ten-minutes.ogg");
        long before = GC.GetTotalMemory(true);
        var profile = Profile(new { a = new { file = "ten-minutes.ogg" } });
        AllocationCheck.Zero(() =>
        {
            using var mixer = new SoundMixer(profile.Load(), realtime: true);
            mixer.SetMusic("a");
            Assert.True(SpinWait.SpinUntil(() => mixer.BufferedFrames >= 8192, 5000));
            var block = new float[256];
            mixer.Mix(block);
            long delta = GC.GetTotalMemory(true) - before;
            Assert.True(delta < 32 * 1024 * 1024, $"Heap growth {delta}");
            long start = Stopwatch.GetTimestamp();
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 60; i++) mixer.Mix(block);
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var elapsed = Stopwatch.GetElapsedTime(start);
            Assert.False(mixer.Underrun);
            output.WriteLine($"10 min Vorbis, heap delta {delta} B, 7680 frames in {elapsed.TotalMilliseconds:F3} ms, allocated {bytes} B");
            return bytes;
        }, output.WriteLine);

        // Also traverse the entire file, including the final packet. Bound retained state
        // in the middle and at the end rather than inferring it from startup alone.
        using var full = new SoundMixer(profile.Load());
        full.SetMusic("a");
        var buffer = new float[9600];
        long retained = 0;
        long start = Stopwatch.GetTimestamp();
        for (int i = 1; i <= 6000; ++i)
        {
            full.Mix(buffer);
            if (i % 1000 == 0) retained = Math.Max(retained, GC.GetTotalMemory(true) - before);
        }
        var elapsed = Stopwatch.GetElapsedTime(start);
        Assert.True(retained < 32 * 1024 * 1024, $"Playback heap growth {retained}");
        Assert.Equal(0, full.Peak);
        output.WriteLine($"Full Vorbis decode and mix, peak observed heap delta {retained} B, 28800000 frames in {elapsed.TotalMilliseconds:F1} ms");
    }
}
