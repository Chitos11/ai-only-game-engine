using Engine.Core;
using Engine.ThreeD;
using Engine.TwoD;
using Skyway;
using Sunpost;

namespace Engine.Tests;

public class SampleSnapshotTests
{
    private static T[] Inputs<T>(string folder, string replay) where T : struct =>
        GameJson.Read<Segment<T>[]>(Path.Combine(AppContext.BaseDirectory, folder, replay))
            .SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray();

    private static CourierGame Courier() =>
        new(GameJson.Read<Route>(Path.Combine(AppContext.BaseDirectory, "sunpost", "level.json")));

    private static SkyGame Pilot() =>
        new(GameJson.Read<Course>(Path.Combine(AppContext.BaseDirectory, "skyway", "level.json")));

    [Theory]
    [InlineData("win.json", 410, new[] { 0, 1, 100, 250, 409 })]
    [InlineData("fall.json", 103, new[] { 0, 102 })]
    public void SunpostRestoresEveryRemainingHashAndRewindsTheCamera(string replay, int end, int[] ticks)
    {
        CheckReplay(Courier, Inputs<Control>("sunpost", replay), end, ticks, game =>
        {
            Assert.Same(game.World.Find("courier").Get<BoxBody2D>(), game.Player);
            return (game.Player.Center, game.Camera.Center);
        });
    }

    [Theory]
    [InlineData("win.json", 380, new[] { 0, 1, 100, 250, 379 })]
    [InlineData("fall.json", 87, new[] { 0, 86 })]
    public void SkywayRestoresEveryRemainingHashAndRewindsTheCamera(string replay, int end, int[] ticks)
    {
        CheckReplay(Pilot, Inputs<Drive>("skyway", replay), end, ticks, game =>
        {
            Assert.Same(game.World.Find("pilot").Get<BoxBody3D>(), game.Player);
            return (game.Player.Center, game.Camera.Position);
        });
    }

    private static void CheckReplay<TGame, TInput, TView>(Func<TGame> create, TInput[] inputs, int end,
        int[] ticks, Func<TGame, TView> view) where TGame : Simulation<TInput>
    {
        var reference = create();
        Assert.Empty(reference.Components.Inspect(reference.World).Unregistered);
        var hashes = new string[end + 1];
        var views = new TView[end + 1];
        var saved = new Dictionary<int, byte[]>();
        for (int i = 0; i <= end; i++)
        {
            if (i > 0) reference.Step(inputs[i - 1]);
            Assert.Equal(i, reference.Tick);
            hashes[i] = reference.StateHash();
            views[i] = view(reference);
            if (ticks.Contains(i) || i == end) saved.Add(i, reference.SaveSnapshot());
        }
        Assert.True(reference.Finished);

        void Resume(TGame game, int tick)
        {
            game.RestoreSnapshot(saved[tick]);
            for (int i = tick; i <= end; i++)
            {
                if (i > tick) game.Step(inputs[i - 1]);
                Assert.Equal(i, game.Tick);
                Assert.Equal(hashes[i], game.StateHash());
                Assert.Equal(views[i], view(game));
            }
            Assert.True(game.Finished);
        }

        foreach (int tick in saved.Keys) Resume(create(), tick);
        Resume(reference, ticks.Contains(100) ? 100 : 0);
    }

    [Fact]
    public void HoldingASecondJumpInMidairPreservesTheBufferAndFacing()
    {
        var game = Courier();
        game.Step(new(-1, true));
        game.Step(new(0, false));
        game.Step(new(0, true));
        var state = game.Components.Inspect(game.World).Resources["sunpost.progress"];
        Assert.True(state.GetProperty("held").GetBoolean());
        Assert.Equal(6, state.GetProperty("buffer").GetInt32());
        var copy = Courier();
        copy.RestoreSnapshot(game.SaveSnapshot());
        Assert.Equal(-1, copy.Facing);
        Assert.Equal(game.StateHash(), copy.StateHash());
        var inputs = Enumerable.Repeat(new Control(0, true), 47).Concat(Inputs<Control>("sunpost", "win.json"));
        foreach (var input in inputs)
        {
            game.Step(input);
            copy.Step(input);
            Assert.Equal(game.StateHash(), copy.StateHash());
            if (game.Finished) break;
        }
        Assert.True(copy.Finished);
    }

    [Fact]
    public void RestoredWallComponentsRebuildTheSkywayCollisionCache()
    {
        var source = Pilot();
        source.World.ForEach<Box3D>((Entity e, ref Box3D wall) =>
        {
            if (e.Id == "wall-1") wall = new(new(0, .625f, -2), wall.Size);
        });
        var game = Pilot();
        game.RestoreSnapshot(source.SaveSnapshot());
        for (int i = 0; i < 20; i++) game.Step(new(0, -1));
        Assert.Equal(-1.1f, game.Player.Center.Z, 3);
    }
}
