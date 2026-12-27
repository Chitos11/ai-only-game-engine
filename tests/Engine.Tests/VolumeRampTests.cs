using Engine.Cli;

namespace Engine.Tests;

public sealed partial class MusicTests
{
    [Theory]
    [InlineData("master")]
    [InlineData("music")]
    [InlineData("effects")]
    [InlineData("mute")]
    public void PlayerLevelsRampForTenMillisecondsAndReverseFromCurrentValue(string control)
    {
        Wave(FileName("constant.wav"), 48000, 1, 1024, (_, _) => 16384);
        var files = Profile(new { a = new { file = "constant.wav", loop = true } }).Load();
        float[] Render(int block)
        {
            float[] samples = null!;
            AllocationCheck.Zero(() =>
            {
                using var mixer = new SoundMixer(files);
                if (control == "effects") mixer.Add(Enumerable.Repeat(.5f, 6000).ToArray());
                else mixer.SetMusic("a");
                var levels = mixer.Levels;
                void Set(bool down)
                {
                    float target = down ? 0 : .75f;
                    switch (control)
                    {
                        case "effects": levels.Effects = target; break;
                        case "music": levels.Music = target; break;
                        case "master": levels.Master = target; break;
                        default: levels.Master = .75f; levels.Muted = down; break;
                    }
                }
                int at = 0;
                samples = new float[5000];
                void Until(int end)
                {
                    while (at < end)
                    {
                        int count = Math.Min(end - at, block);
                        mixer.Mix(samples.AsSpan(2 * at, 2 * count));
                        at += count;
                    }
                }
                Set(false);
                Until(1);
                long start = GC.GetAllocatedBytesForCurrentThread();
                Set(true);
                Until(121);
                Set(false);
                Until(601);
                Set(true);
                Until(1201);
                Set(false);
                Until(2500);
                long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
                return bytes;
            }, output.WriteLine, $"({control}, block={block})", nameof(PlayerLevelsRampForTenMillisecondsAndReverseFromCurrentValue));
            return samples;
        }

        var actual = Render(1);
        foreach (int block in new[] { 127, 512, 1024 }) Assert.Equal(actual, Render(block));
        for (int i = 0; i < actual.Length / 2; ++i)
        {
            double fraction = i switch
            {
                <= 120 => 1 - i / 480d,
                <= 600 => .75 + .25 * (i - 120) / 480,
                <= 1080 => (1080 - i) / 480d,
                <= 1200 => 0,
                _ => Math.Min(1, (i - 1200) / 480d)
            };
            Assert.InRange(Math.Abs(.375 * fraction - actual[2 * i]), 0, 1e-7);
            Assert.Equal(actual[2 * i], actual[2 * i + 1]);
            if (i > 0) Assert.InRange(Math.Abs(actual[2 * i] - actual[2 * i - 2]), 0, .375 / 480 + 1e-7);
        }
    }
}
