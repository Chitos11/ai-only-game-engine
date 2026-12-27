using System.Diagnostics;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Starter;

namespace Engine.Tests;

public sealed partial class MusicTests
{
    private readonly record struct Pos(float X, float Y, float Vx, float Vy);

    private sealed class Crowd : Simulation<int>
    {
        public Crowd(int count) : base(60)
        {
            Components.Register<Pos>("test.pos");
            for (int i = 0; i < count; ++i) World.Spawn("e" + i).Add(new Pos(i, i, 1, 1));
        }

        protected override void Update(int input) { }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(5000)]
    public void WindowMusicOnlyAllocatesAtHashChecks(int count)
    {
        foreach (bool music in new[] { false, true })
        {
            AllocationCheck.Zero(() =>
            {
                var game = new Crowd(count);
                int calls = 0;
                var profile = new SoundProfile<Crowd, int>("unused", [], _ => (_, _) => { })
                {
                    Music = music ? _ => { ++calls; return "t"; } : null
                };
                var session = profile.Start(game);
                for (int i = 0; i < 200; ++i)
                {
                    game.Step(0);
                    session.Collect();
                }
                var times = new double[300];
                long ordinary = 0;
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < times.Length; ++i)
                {
                    game.Step(0);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    long time = Stopwatch.GetTimestamp();
                    session.Collect();
                    times[i] = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                    if (game.Tick % game.TickRate != 0)
                        ordinary += GC.GetAllocatedBytesForCurrentThread() - before;
                }
                long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
                Array.Sort(times);
                output.WriteLine($"N={count} music={music} median={(times[149] + times[150]) / 2:F6} ms p95={times[284]:F6} ms " +
                    $"step+collect={bytes / 300d:F1} B/tick ordinary={ordinary} B");
                Assert.Equal(music ? 501 : 0, calls);
                return ordinary;
            }, output.WriteLine, $"({count}, music={music})");
        }
    }

    [Fact]
    public void CliChecksMusicMutationBetweenCheckpoints()
    {
        var profile = new SoundProfile<Demo, Input>(Write("sounds.json", """{"format":1,"sounds":{}}"""),
            [], _ => (_, _) => { })
        {
            Music = g =>
            {
                if (g.Tick == 2) g.World.Read<Position>()[0].X++;
                return null;
            }
        };
        var cli = Game(profile);
        var checks = Write("checks.json", """[{"tick":3,"music":null}]""");
        foreach (var error in new[] { Call(cli, 3, "sound", "--ticks", "3"), Call(cli, 3, "verify", "--checks", checks) })
        {
            Assert.Equal(2, (int)error["tick"]!);
            Assert.Equal("sound", (string?)error["phase"]);
            Assert.Contains("state", error["error"]!.ToString());
        }
    }

    [Fact]
    public void OnlySustainedStereoSilenceCountsAcrossBlocksTicksAndEndOfFile()
    {
        // Each 2,400-frame tick contains two full 1,024-frame blocks and a tail.
        Wave(FileName("gaps.wav"), 48000, 2, 4800, (i, c) =>
            (short)(c == 0 || i < 479 || i is >= 900 and < 1380 or >= 2200 and < 2800 or >= 4320 ? 0 : 123));
        using var file = new WaveExport(FileName("mix.wav"), 20, Profile(new { a = new { file = "gaps.wav" } }).Assets());
        file.At(0, "a", []);
        file.At(1, "a", []);
        var mix = JsonNode.Parse(GameJson.Write(file.Finish(1)))!;
        var gaps = mix["silence"]!.AsArray();
        Assert.Equal(3, gaps.Count);
        Assert.Equal([900, 2200, 4320], gaps.Select(g => (int)g!["from"]!));
        Assert.Equal([1380, 2800, 4800], gaps.Select(g => (int)g!["to"]!));
        Assert.Equal(3, (int)mix["silenceCount"]!);
        Assert.Equal(1560, (int)mix["silentFrames"]!);
    }

    [Fact]
    public void SoundCapsBothListsAndStillCountsTheWholeRecording()
    {
        Wave(FileName("tone.wav"), 48000, 1, 800, (_, _) => 4096);
        var profile = new SoundProfile<Demo, Input>(Write("sounds.json",
            """{"format":1,"sounds":{},"music":{"a":{"file":"tone.wav"}}}"""),
            [], _ => (_, _) => { }) { Music = g => g.Tick % 2 == 0 ? "a" : null };
        var row = Call(Game(profile), 0, "sound", "--ticks", "249", "--limit", "1", "--out", FileName("mix.wav"));
        var changes = row["music"]!.AsArray();
        Assert.Equal(100, changes.Count);
        Assert.Equal(0, (int)changes[0]!["tick"]!);
        Assert.Equal(99, (int)changes[^1]!["tick"]!);
        Assert.Null(changes[^1]!["name"]);
        Assert.Equal(250, (int)row["musicCount"]!);
        var mix = row["mix"]!;
        var gaps = mix["silence"]!.AsArray();
        Assert.Equal(100, gaps.Count);
        Assert.Equal(800, (int)gaps[0]!["from"]!);
        Assert.Equal(200 * 800, (int)gaps[^1]!["to"]!);
        Assert.Equal(125, (int)mix["silenceCount"]!);
        Assert.Equal(125 * 800, (int)mix["silentFrames"]!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RapidChangesReleaseEvictedFilesAndFinishOnOneTrack(bool realtime)
    {
        var names = Enumerable.Range(0, 128).Select(i => $"tone{i}").ToArray();
        foreach (var name in names)
            Wave(FileName(name + ".wav"), 48000, 1, 1024, (_, _) => 4096);
        var profile = Profile(names.ToDictionary(n => n, n => new { file = n + ".wav", loop = true, fadeMs = 60000 }));
        void CheckClosed(int index)
        {
            using var exclusive = File.Open(FileName(names[index] + ".wav"), FileMode.Open, FileAccess.Read, FileShare.None);
        }
        using (var mixer = new SoundMixer(profile.Load(), realtime))
        {
            var samples = new float[1600];
            for (int i = 0; i < names.Length; ++i)
            {
                mixer.SetMusic(names[i]);
                // Equal ramp lengths and intervals make the oldest remaining gain the smallest.
                if (i >= 8) CheckClosed(i - 8);
                mixer.Mix(samples);
            }
            if (!realtime)
            {
                for (int i = 1; i < 3600; ++i) mixer.Mix(samples);
                for (int i = names.Length - 8; i < names.Length - 1; ++i) CheckClosed(i);
                mixer.Mix(samples);
                Assert.All(samples, value => Assert.Equal(.125f, value));
            }
        }
        for (int i = names.Length - 8; i < names.Length; ++i) CheckClosed(i);
    }

    [Fact]
    public void NinthTrackDropsSmallestGainInsteadOfTheOldestOrIncomingTrack()
    {
        var assets = new Dictionary<string, object>();
        for (int i = 0; i < 9; ++i)
        {
            string file = i + ".wav";
            Wave(FileName(file), 48000, 1, 512, (_, _) => (short)((i + 1) * 2048));
            assets.Add(i.ToString(), new { file, loop = true, fadeMs = i == 0 ? 0 : 100 });
        }
        using var mixer = new SoundMixer(Profile(assets).Load());
        mixer.SetMusic("0");
        var samples = new float[2400];
        for (int track = 1; track <= 8; ++track)
        {
            mixer.SetMusic(track.ToString());
            mixer.Mix(samples);
            // Each change is a quarter of a fade apart, so prior gains decay by exactly 3/4.
            for (int i = 0; i < 1200; ++i)
            {
                float t = i / 4800f, sum = 0;
                for (int old = 0; old < track; ++old)
                {
                    if (track == 8 && old == 1) continue;
                    float gain = (old == 0 ? 1 : .25f) * (float)Math.Pow(.75, track - 1 - old);
                    sum += (old + 1) / 16f * (gain - gain * t);
                }
                sum += (track + 1) / 16f * t;
                Assert.Equal(sum, samples[2 * i]);
                Assert.Equal(sum, samples[2 * i + 1]);
            }
        }
    }

    [Fact]
    public void FinishingEightWayFadeDoesNotAllocateOnAudioThread()
    {
        Wave(FileName("tone.wav"), 48000, 1, 1024, (_, _) => 8192);
        var tracks = Enumerable.Range(0, 8).ToDictionary(i => "t" + i,
            _ => new { file = "tone.wav", loop = true, fadeMs = 10 });
        AllocationCheck.Zero(() =>
        {
            using var mixer = new SoundMixer(Profile(tracks).Load(), realtime: true);
            var buffer = new float[960];
            foreach (var name in tracks.Keys)
            {
                mixer.SetMusic(name);
                mixer.Mix(buffer.AsSpan(0, 2));
            }
            long before = GC.GetAllocatedBytesForCurrentThread();
            mixer.Mix(buffer);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(.25f, buffer[^1]);
            Assert.False(mixer.Underrun);
            return bytes;
        }, output.WriteLine);
    }

    [Fact]
    public void RapidChangesMixIdenticallyAcrossBlockSizes()
    {
        Wave(FileName("tone.wav"), 48000, 1, 1137, (i, _) => (short)(i * 17));
        var names = Enumerable.Range(0, 128).Select(i => $"tone{i}").ToArray();
        var assets = Profile(names.ToDictionary(n => n, _ => new { file = "tone.wav", loop = true, fadeMs = 60000 })).Load();
        float[] Mix(int block)
        {
            var samples = new float[names.Length * 1600 + 4096];
            long before = GC.GetTotalMemory(true);
            using var mixer = new SoundMixer(assets);
            for (int i = 0; i < names.Length; ++i)
            {
                mixer.SetMusic(names[i]);
                for (int j = 0; j < 800; j += block)
                    mixer.Mix(samples.AsSpan(i * 1600 + j * 2, Math.Min(block, 800 - j) * 2));
            }
            // Keep mixing after the last switch so even 1,024-frame blocks run in full.
            for (int j = 0; j < 2048; j += block)
                mixer.Mix(samples.AsSpan(names.Length * 1600 + j * 2, Math.Min(block, 2048 - j) * 2));
            if (block == 512)
            {
                long delta = GC.GetTotalMemory(true) - before;
                var buffer = new float[960];
                var times = new double[300];
                for (int i = 0; i < times.Length; ++i)
                {
                    long time = Stopwatch.GetTimestamp();
                    mixer.Mix(buffer);
                    times[i] = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                }
                Array.Sort(times);
                output.WriteLine($"128 changes, heap delta {delta} B, 480 frames median {(times[149] + times[150]) / 2:F6} ms");
            }
            return samples;
        }
        var expected = Mix(1);
        foreach (int block in new[] { 127, 512, 1024 })
            Assert.True(expected.AsSpan().SequenceEqual(Mix(block)));
    }

    [Fact]
    public void UnsupportedPcmReportsAllowedFormat()
    {
        Wave(FileName("surround.wav"), 48000, 6, 8, (_, _) => 0);
        var error = Call(Game(Profile(new { a = new { file = "surround.wav" } })), 2, "validate");
        Assert.Equal("$.music.a.file", (string?)error["errors"]![0]!["path"]);
        string message = error["error"]!.ToString();
        Assert.Contains("1 or 2 channels", message);
        Assert.Contains("8, 16, 24 or 32 bits", message);
        Assert.Contains("1 to 384000 Hz", message);
    }
}
