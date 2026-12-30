using System.Numerics;
using System.Runtime.CompilerServices;
using Engine.Core;
using Engine.ThreeD;
using Engine.TwoD;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class CollisionReaderTests(ITestOutputHelper log)
{
    private sealed class Scene
    {
        public readonly World World = new();
        public readonly CollisionSpace2D Flat;
        public readonly CollisionSpace3D Volume;

        public Scene(int offset)
        {
            Flat = CollisionSpace2D.Create(World, new CollisionLayer2D("actor", ["wall"], []),
                new CollisionLayer2D("wall", [], []));
            Volume = CollisionSpace3D.Create(World, new CollisionLayer3D("wall", [], []));
            for (int i = 0; i < 8; i++)
                World.Spawn($"a{i}").Add(new CollisionBody2D(new(16 + 32 * i, 16), "actor", radius: 4));
            for (int i = 0; i < 24; i++)
                Add($"w{i}", new(40 + 16 * (i % 6) + offset, 40 + 24 * (i / 6)));
            Add("swap", new(96));
        }

        private void Add(string name, Vector2 p)
        {
            var entity = World.Spawn(name);
            entity.Add(new CollisionBody2D(p, "wall", size: new(12)));
            entity.Add(new CollisionBody3D(new(p, 0), "wall", size: new(12)));
        }

        public void Change(int round)
        {
            if (round > 0) World.Remove("moving");
            Add("moving", new(20 + round % 18, 28));
            World.ForEach((Entity e, ref CollisionBody2D b) =>
            {
                if (e.Id == "swap") b = new(new(24, 20 + round % 24), "wall", radius: 6);
            });
            World.ForEach((Entity e, ref CollisionBody3D b) =>
            {
                if (e.Id == "swap") b = new(new(24, 20 + round % 24, 0), "wall", radius: 6);
            });
        }

        public (long, long, long) Counts => (Flat.NarrowPhaseTests, Volume.NarrowPhaseTests, Volume.BoundsTests);
    }

    private sealed class Reader(int id)
    {
        private readonly CollisionTarget2D[] flat = new CollisionTarget2D[6];
        private readonly CollisionTarget3D[] volume = new CollisionTarget3D[6];
        private readonly Pathfinder2D finder = new(8, 8, 32);
        private PathWalk2D walk;
        private readonly string actor = $"a{id}";

        public object?[] Read(Scene scene, int round)
        {
            var p = new Vector2(16, 16 + id * 3);
            var q = new Vector3(p, 0);
            var a = scene.Flat;
            var b = scene.Volume;
            object?[] hits = [a.Raycast(p, new(144), "wall"), b.Raycast(q, new(144, 144, 0)),
                a.CastBox(p, new(8), new(130, 70)), b.CastBox(q, new(8), new(130, 70, 0)),
                a.CastCircle(p, 5, new(30, 82), "wall"), b.CastSphere(q, 5, new(30, 82, 0))];
            if ((id + round) % 5 == 0)
            {
                Assert.Throws<ArgumentException>(() => a.Raycast(p, default, "unknown"));
                Assert.Throws<ArgumentException>(() => b.Raycast(q, default, "unknown"));
            }
            var box = a.OverlapBox(p, new(120), flat, "wall");
            var box3 = b.OverlapBox(q, new(120), volume);
            var first = flat[..Math.Min(flat.Length, box)];
            var first3 = volume[..Math.Min(volume.Length, box3)];
            var circle = a.OverlapCircle(p, 24, flat, "wall");
            var sphere = b.OverlapSphere(q, 24, volume);
            var path = finder.Find(a, actor, new(240, 240), ref walk);
            return [.. hits, box, box3, .. first, .. first3, circle, sphere,
                .. flat.Take(circle), .. volume.Take(sphere), path, walk.Status, .. walk.Remaining.ToArray()];
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void FirstReadsAndPathsMatchSerialOrder(int count)
    {
        const int rounds = 202; // First use of each space, then 200 mixed add/remove/replace phases.
        Scene[] actual = [new(0), new(16)], expected = [new(0), new(16)];
        var serial = Enumerable.Range(0, count).Select(i => new Reader(i)).ToArray();
        var results = new object?[count][];
        using var phase = new Barrier(count + 1);
        using var stop = new CancellationTokenSource();
        Exception? failure = null;
        var threads = Enumerable.Range(0, count).Select(i => new Thread(() =>
        {
            try
            {
                var reader = new Reader(i);
                for (int r = 0; r < rounds; r++)
                {
                    phase.SignalAndWait(stop.Token);
                    results[i] = reader.Read(actual[r % 2], r);
                    phase.SignalAndWait(stop.Token);
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref failure, ex, null);
                stop.Cancel();
            }
        })).ToArray();
        foreach (var thread in threads) thread.Start();
        try
        {
            for (int r = 0; r < rounds; r++)
            {
                var scene = actual[r % 2];
                var reference = expected[r % 2];
                scene.Change(r / 2);
                reference.Change(r / 2);
                phase.SignalAndWait(stop.Token);
                phase.SignalAndWait(stop.Token);
                for (int i = 0; i < count; i++) Assert.Equal(serial[i].Read(reference, r), results[i]);
                Assert.Equal(reference.Counts, scene.Counts);
            }
        }
        catch (OperationCanceledException) when (failure != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
        finally
        {
            stop.Cancel();
            foreach (var thread in threads) thread.Join();
        }
    }

    [Fact]
    public void WarmReadersDoNotAllocateOrRootWorlds()
    {
        AllocationCheck.Zero(Measure, log.WriteLine);
        var world = DiscardScene();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(world.IsAlive);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference DiscardScene()
    {
        Scene scene = new(0);
        new Reader(0).Read(scene, 1);
        return new WeakReference(scene.World);
    }

    private static long Measure()
    {
        Scene scene = new(0);
        var flat = new CollisionTarget2D[8];
        var volume = new CollisionTarget3D[8];
        for (int i = 0; i < 50; i++) Query();
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) Query();
        return GC.GetAllocatedBytesForCurrentThread() - start;

        void Query()
        {
            var a = scene.Flat;
            var b = scene.Volume;
            a.Raycast(default, new(180), "wall");
            b.Raycast(default, new(180, 180, 0));
            a.CastBox(default, new(8), new(160, 120));
            b.CastBox(default, new(8), new(160, 120, 0));
            a.CastCircle(default, 4, new(120));
            b.CastSphere(default, 4, new(120, 120, 0));
            a.OverlapBox(default, new(220), flat);
            b.OverlapBox(default, new(220), volume);
            a.OverlapCircle(default, 140, flat);
            b.OverlapSphere(default, 140, volume);
        }
    }
}
