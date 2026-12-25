using Engine.Cli;
using Engine.Core;
using Relay;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public sealed class SampleSoundTests
{
    private static string Data(string folder, string name) =>
        Path.Combine(AppContext.BaseDirectory, folder, name + ".json");

    // The old Windows hosts compared the counter before and after each step (one sound per increase).
    private static void Compare<TGame, TInput>(string folder, string replay, Func<string, TGame> load,
        Func<TGame, int> collected, string name, SoundProfile<TGame, TInput> profile)
        where TGame : Simulation<TInput> where TInput : struct
    {
        var control = load(Data(folder, "level"));
        var game = load(Data(folder, "level"));
        var track = profile.Start(game);
        Assert.Empty(track.Collect());
        foreach (var part in Replay<TInput>.Read(Data(folder, replay)).Inputs)
            for (int i = 0; i < part.Ticks && !control.Finished; i++)
            {
                int before = collected(control);
                control.Step(part.Input);
                game.Step(part.Input);
                var sounds = track.Collect();
                if (collected(control) > before) Assert.Equal(name, Assert.Single(sounds));
                else Assert.Empty(sounds);
                Assert.Equal(control.Tick, game.Tick);
                Assert.Equal(control.StateHash(), game.StateHash());
            }
        Assert.True(game.Finished);
    }

    [Theory]
    [InlineData("win")]
    [InlineData("hit")]
    public void RelayMatchesTheOriginalWindow(string replay) =>
        Compare("data", replay, RelayGame.Load, g => g.Collected, "pickup", RelaySounds.Create("unused"));

    [Theory]
    [InlineData("win")]
    [InlineData("fall")]
    public void SkywayMatchesTheOriginalWindow(string replay) =>
        Compare("skyway", replay, SkyGame.Load, g => g.Collected, "core", SkySounds.Create("unused"));

    [Theory]
    [InlineData("win")]
    [InlineData("fall")]
    public void SunpostMatchesTheOriginalWindow(string replay) =>
        Compare("sunpost", replay, CourierGame.Load, g => g.Taken, "letter", CourierSounds.Create("unused"));

    [Fact]
    public void ResumeAndRestartTakeFreshBaselinesWithoutRepeatingPastLetters()
    {
        var profile = CourierSounds.Create("unused");
        var game = CourierGame.Load(Data("sunpost", "level"));
        var track = profile.Start(game);
        var tape = new Recording<Control>();
        int heard = 0;
        bool loaded = false;
        foreach (var part in Replay<Control>.Read(Data("sunpost", "win")).Inputs)
            for (int i = 0; i < part.Ticks && !game.Finished; i++)
            {
                tape.Append(part.Input);
                game.Step(part.Input);
                heard += track.Collect().Count;
                Assert.Equal(game.Taken, heard);
                if (game.Tick != 210) continue;
                Assert.Equal(4, heard);
                game = CourierGame.Resume(game.SceneJson, game.Save(tape), out tape);
                track = profile.Start(game);
                Assert.Empty(track.Collect());
                loaded = true;
            }
        Assert.True(loaded);
        Assert.Equal(8, heard);
        var fresh = game.Restart();
        track = profile.Start(fresh);
        fresh.Step(default);
        Assert.Equal(0, fresh.Taken);
        Assert.Empty(track.Collect());
    }
}
