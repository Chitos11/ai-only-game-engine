using Engine.Core;
using Engine.Physics2D;
using Engine.TwoD;
using System.Numerics;

namespace Engine.Tests;

public class SceneTests
{
    private sealed class Resource : IDisposable
    {
        public int Releases { get; private set; }
        public void Dispose() => Releases++;
    }

    [Fact]
    public async Task SharedLoadsAreDeduplicatedAndReleasedAfterTheLastLease()
    {
        var source = new TaskCompletionSource<Resource>();
        int loads = 0;
        var assets = new AssetCache<Resource>(id => { loads++; return source.Task; });
        var a = assets.AcquireAsync("tile");
        var b = assets.AcquireAsync("tile");
        var resource = new Resource();
        source.SetResult(resource);
        var first = await a;
        var second = await b;
        Assert.Equal(1, loads);
        Assert.Same(first.Value, second.Value);
        first.Dispose();
        first.Dispose();
        Assert.Equal(0, resource.Releases);
        second.Dispose();
        Assert.Equal(1, resource.Releases);
        Assert.Throws<ObjectDisposedException>(() => second.Value);
    }

    [Fact]
    public async Task FailedLoadsCanBeRetriedAndCancelledWaitersCannotDisposeSharedAssets()
    {
        int loads = 0;
        var source = new TaskCompletionSource<Resource>();
        var cache = new AssetCache<Resource>(id => ++loads == 1 ? throw new IOException() : source.Task);
        await Assert.ThrowsAsync<IOException>(() => cache.AcquireAsync("icon"));
        using var cancel = new CancellationTokenSource();
        var cancelled = cache.AcquireAsync("icon", cancel.Token);
        var valid = cache.AcquireAsync("icon");
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        var item = new Resource();
        source.SetResult(item);
        var lease = await valid;
        Assert.Equal(0, item.Releases);
        lease.Dispose();
        Assert.Equal(1, item.Releases);
        Assert.Equal(2, loads);
    }

    [Fact]
    public void PrepareScenesBeforeReplacingAndCleanUpFailedFactories()
    {
        using var scenes = new SceneSet();
        var keep = scenes.Persistent.Spawn("global");
        var resource = new Resource();
        var old = scenes.Load("a", scene => scene.Own(resource));
        var partial = new Resource();
        Assert.Throws<IOException>(() => scenes.Load("bad", scene => { scene.Own(partial); throw new IOException(); }));
        Assert.Same(old, scenes.Active);
        Assert.Equal(1, partial.Releases);
        var next = scenes.Load("b", scene => scene.World.Spawn("local"), additive: true);
        Assert.Equal(0, resource.Releases);
        Assert.Equal(2, scenes.Loaded.Count);
        scenes.Unload("a");
        Assert.Equal(1, resource.Releases);
        Assert.Same(next, scenes.Active);
        Assert.Same(keep, scenes.Persistent.Find("global"));
        var broken = new Prefab(e => { e.Add(1); e.Add(2); });
        Assert.Throws<InvalidOperationException>(() => broken.Spawn(next.World, "bad"));
        Assert.Single(next.World.Entities);
    }

    [Fact]
    public void InputReplayThroughTwoRoomsKeepsChangesAndUsesFrameAccurateTriggers()
    {
        // A fixed-tick integration test with synthetic shapes and independent room state.
        var tape = new Recording<bool>();
        tape.Append(true);
        for (int i = 0; i < 6; i++) tape.Append(false);
        static string Run(IReadOnlyList<Segment<bool>> inputs)
        {
            using var scenes = new SceneSet();
            var progress = new Dictionary<string, int>();
            var target = new Prefab(e => e.Add(1));
            var clock = new GameTime();
            var physics = new PhysicsWorld2D(Vector2.Zero);
            var tool = new Animator2D(60);
            bool active = false;
            tool.Marker += name => active = name == "on";
            var pilot = scenes.Persistent.Spawn("pilot").Add(new Transform2D());
            var room = scenes.Load("a", s => target.Spawn(s.World, "switch"));
            physics.Create("switch", new(1, 0)).Circle(.25f, sensor: true);
            var fsm = new StateMachine<int, string>(0);
            fsm.On(0, "touch", 1);
            fsm.Changed += (_, state) => { progress[room.Id] = state; clock.Freeze(2); };
            var clip = new AnimationClip2D(30, [new(2), new(7, 1, "on"), new(4, 1, "off")]);
            var trace = new List<int>();
            foreach (var segment in inputs)
            for (int i = 0; i < segment.Ticks; i++)
            {
                if (clock.Advance() == 0) continue;
                if (segment.Input) tool.Play(clip);
                tool.Advance();
                physics.Step(1f / 60);
                if (active && physics.OverlapCircle(new(1, 0), .3f, includeSensors: true).Count > 0)
                    fsm.Post("touch");
                fsm.Step();
                trace.Add(fsm.State);
            }
            Assert.Equal([0, 1, 1, 1, 1], trace);
            Assert.False(active);
            scenes.Load("b", _ => { });
            var restored = GameJson.Write(progress);
            scenes.Load("a", s => { if (!progress.ContainsKey(s.Id)) target.Spawn(s.World, "switch"); });
            Assert.Empty(scenes.Active!.World.Entities);
            Assert.Same(pilot, scenes.Persistent.Find("pilot"));
            return restored;
        }
        Assert.Equal(Run(tape.Segments), Run(tape.Segments));
    }
}
