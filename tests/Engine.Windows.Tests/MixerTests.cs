using Engine.Audio;

namespace Engine.Windows.Tests;

public class MixerTests
{
    private static string FileName => Path.Combine(AppContext.BaseDirectory, "pickup.wav");

    [Fact]
    public void VoicesMixInStereoWithIndependentBusGainAndSampleAccurateStart()
    {
        using var mixer = new AudioMixer();
        using var reference = new AudioMixer();
        reference.Play(FileName);
        float[] original = new float[8192], actual = new float[8192];
        reference.Read(original);
        Assert.Contains(original, f => Math.Abs(f) > .001f);
        mixer.SetGain("one", .5f);
        mixer.Play(FileName, "one", gain: .5f);
        mixer.Play(FileName, "two", gain: .25f, delayFrames: 1024);
        mixer.Read(actual);
        for (int i = 0; i < actual.Length; i++)
            Assert.Equal(.25f * (original[i] + (i < 2048 ? 0 : original[i - 2048])), actual[i], 5);
    }

    [Fact]
    public void EofLoopStopAndInvalidInputsDoNotNeedAnOutputDevice()
    {
        using var mixer = new AudioMixer();
        mixer.Play(FileName);
        int loop = mixer.Play(FileName, loop: true, pan: -1);
        var buffer = new float[96000];
        mixer.Read(buffer);
        Assert.Equal(1, mixer.Playing);
        Assert.True(mixer.Stop(loop));
        Assert.False(mixer.Stop(loop));
        mixer.Read(buffer);
        Assert.True(buffer.AsSpan().IndexOfAnyExcept(0f) < 0);
        Assert.Throws<ArgumentOutOfRangeException>(() => mixer.Play(FileName, gain: -1));
        Assert.Throws<NotSupportedException>(() => mixer.Play("bad.unknown"));
        Assert.Throws<ArgumentException>(() => mixer.Read(new float[3]));
        Assert.Equal(0, mixer.Playing);
    }
}
