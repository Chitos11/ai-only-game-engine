using System.Diagnostics;
using System.Numerics;
using System.Text;
using Engine.Cli;
using Engine.Core;
using Engine.Rendering;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class ParticleTests(ITestOutputHelper log)
{
    private static ParticleCatalog Read(string effect, SpriteImages? images = null) =>
        ParticleFiles.Parse(Encoding.UTF8.GetBytes("{\"format\":1,\"effects\":{\"hit\":{" + effect + "}}}"), images);

    private static readonly ParticleEmitter Hit = new("hit", 8, new(10, 20), 0, 812);

    [Fact]
    public void BurstUsesLocalTimeAndHoldsTheEndValuesForTheLastTick()
    {
        var fx = Read("""
            "count":1,"life":5,"speed":6,"gravity":2,"drag":0.25,
            "rotation":10,"spin":-4,"startSize":8,"endSize":4,"sizeCurve":"quadIn",
            "startColor":"#002040ff","endColor":"#4080c001"
            """)["hit"];
        Span<Particle> p = stackalloc Particle[1];
        Assert.Equal(0, fx.Sample(default, 8, 0, p));
        Assert.Equal(0, fx.Sample(Hit, 7, .9999, p));
        Assert.Equal(1, fx.Sample(Hit, 7, 1, p));
        Assert.Equal(new Particle(new(10, 20), 8, new(0, 32, 64), 10, 0), p[0]);
        Assert.Equal(1, fx.Sample(Hit, 10, 0, p));
        Assert.Equal(new Particle(new(18, 24), 7, new(32, 80, 128, 128), 2, 2), p[0]);
        Assert.Equal(1, fx.Sample(Hit, 12, 0, p));
        Assert.Equal(new Particle(new(22, 36), 4, new(64, 128, 192, 1), -6, 4), p[0]);
        Assert.Equal(1, fx.Sample(Hit, 12, .9999, p));
        Assert.Equal(0, fx.Sample(Hit, 13, 0, p));
        Assert.Equal(1, fx.Sample(Hit, 10, 0, p, new(30, 50)));
        Assert.Equal(new Vector2(38, 54), p[0].Position);
        for (int i = 0; i < 4; ++i)
        {
            var moving = new ParticleEmitter("hit", 0, default, i * 90, 99);
            fx.Sample(moving, 2, 0, p);
            Vector2[] expected = [new(8, 4), new(0, 12), new(-8, 4), new(0, -4)];
            Assert.Equal(expected[i], p[0].Position);
        }
    }

    [Fact]
    public void IntervalsSkipDeadGenerationsAndStopBeforeTheNamedTick()
    {
        var fx = Read("\"count\":2,\"life\":5,\"interval\":2")["hit"];
        var e = Hit;
        var p = new Particle[fx.Peak];
        Assert.Equal(6, fx.Peak);
        Assert.Equal(6, fx.Sample(e, 12, 0, p));
        Assert.Equal([4, 4, 2, 2, 0, 0], p.Select(x => x.AgeTicks).ToArray());
        Assert.Equal(4, fx.Sample(e, long.MaxValue, .125, p));
        Assert.Equal(3, p[0].AgeTicks);
        var every = Read("\"count\":1,\"life\":1,\"interval\":1")["hit"];
        Assert.Equal(1, every.Sample(new("hit", 0, default, 0, 1), long.MaxValue, 0, p));
        e.Stop(12);
        e.Stop(15);
        Assert.Equal(12, e.StopTick);
        Assert.Equal(4, fx.Sample(e, 12, 0, p));
        Assert.Equal(2, fx.Sample(e, 14, .9, p));
        Assert.Equal(0, fx.Sample(e, 15, 0, p));
        Assert.Equal(0, fx.Sample(e, long.MaxValue, 0, p));
        var never = Hit;
        never.Stop(8);
        Assert.Equal(0, fx.Sample(never, 8, 0, p));
    }

    [Theory]
    [InlineData("circle", "\"radius\":12")]
    [InlineData("box", "\"width\":24,\"height\":10")]
    public void SameSeedsUseIndependentSlotsAndChangingColorLeavesMotionAlone(string shape, string dimensions)
    {
        string fields = $"""
            "count":64,"life":[8,20],"angle":[-360,360],"speed":[1,3],"shape":"{shape}",{dimensions},
            "startSize":[3,5],"endSize":[6,8],"rotation":[0,45],"spin":[-3,3],"interval":4
            """;
        var fx = Read(fields)["hit"];
        var recolored = Read(fields + ",\"startColor\":\"#12345678\",\"colorCurve\":\"quadOut\"")["hit"];
        var a = new Particle[fx.Peak];
        var b = new Particle[fx.Peak];
        Assert.Equal(64, fx.Sample(Hit, 8, 0, a));
        foreach (var piece in a.Take(64))
        {
            var offset = piece.Position - Hit.Position;
            if (shape == "circle") Assert.InRange(offset.Length(), 0, 12);
            else Assert.True(Math.Abs(offset.X) <= 12 && Math.Abs(offset.Y) <= 5);
        }
        int n = fx.Sample(Hit, 2_000_000_000, .5, a);
        Assert.Equal(n, recolored.Sample(Hit, 2_000_000_000, .5, b));
        Assert.NotEqual(a[n - 1].Color, b[n - 1].Color);
        for (int i = 0; i < n; i++)
            Assert.Equal(a[i], b[i] with { Color = a[i].Color });
        var other = new ParticleEmitter("hit", 8, Hit.Position, 0, Hit.Seed + 1);
        fx.Sample(other, 2_000_000_000, .5, b);
        Assert.NotEqual(a[0].Position, b[0].Position);
        Assert.Equal(n, fx.Sample(Hit, 2_000_000_000, .5, b));
        Assert.Equal(a[..n], b[..n]);
    }

    [Theory]
    [InlineData(30)]
    [InlineData(0)]
    [InlineData(250)]
    public void DrawTimeNeverRewindsOrResurrectsPieces(int speed)
    {
        var clock = new GameClock(scalePercent: speed);
        var fx = Read("\"count\":1,\"life\":10,\"speed\":1")["hit"];
        var e = new ParticleEmitter("hit", 0, default, 0, 44);
        var p = new Particle[1];
        bool gone = false;
        Particle previous = default;
        for (int i = 0; i < 50; i++)
        {
            if (i == 2) clock.Freeze(3);
            for (int j = 0; j <= 128; j++)
            {
                var (tick, fraction) = clock.DrawTime(j / 128d);
                if (fx.Sample(e, tick, fraction, p) == 0) gone = true;
                else
                {
                    Assert.False(gone);
                    Assert.True(p[0].Position.X >= previous.Position.X);
                    if ((speed == 0 || clock.FrozenTicks > 0) && j > 0) Assert.Equal(previous, p[0]);
                    previous = p[0];
                }
            }
            clock.Advance();
        }
        Assert.Equal(speed != 0, gone);
    }

    private sealed class Game : Simulation<int>
    {
        public Game() : base(60)
        {
            Components.RegisterResource<ParticleList>("demo.trail");
            Components.RegisterResource<ParticleEmitter>("demo.fire");
            RandomStreams.Register(Components);
            World.AddResource(new ParticleList(2));
            World.AddResource(default(ParticleEmitter));
            World.AddResource(new RandomStreams(815));
        }

        public ParticleList Trail => World.GetResource<ParticleList>();
        public int Score;
        protected override void Update(int input) =>
            Score += World.GetResource<RandomStreams>().GetStream("points").NextInt(0, 10);
    }

    [Fact]
    public void FullListRejectsNewestThenReusesExpiredSlotsAndRestoresItsOrder()
    {
        var game = new Game();
        var baseline = new Game();
        var restored = new Game();
        restored.RestoreSnapshot(game.SaveSnapshot());
        var effects = Read("\"count\":1,\"life\":2,\"interval\":1");
        var shortLived = new ParticleEmitter("hit", 8, default, 0, 2);
        shortLived.Stop(9);
        Assert.True(game.Trail.TryAdd(Hit, effects));
        Assert.True(game.Trail.TryAdd(shortLived, effects));
        Assert.False(game.Trail.TryAdd(Hit, effects));
        Assert.Equal(Hit, game.Trail[0]);
        Assert.Equal(shortLived, game.Trail[1]);
        restored.RestoreSnapshot(game.SaveSnapshot());
        Assert.Equal(game.StateHash(), restored.StateHash());
        Assert.Equal(shortLived, restored.Trail[1]);
        var next = new ParticleEmitter("hit", 10, default, 0, 5);
        Assert.True(restored.Trail.TryAdd(next, effects));
        Assert.Equal(2, restored.Trail.Count);
        Assert.Equal(Hit, restored.Trail[0]);
        Assert.Equal(next, restored.Trail[1]);
        var history = new ParticleList(4);
        Assert.True(history.TryAdd(shortLived, effects));
        Assert.True(history.TryAdd(next, effects));
        Assert.Equal(1, history.Count);
        Assert.Equal(next, history[0]);
        history.Stop(0, 10);
        Assert.True(history.TryAdd(next, effects));
        Assert.Equal(1, history.Count);
        var pieces = new Particle[2];
        for (int tick = 0; tick <= 50; tick++)
        {
            var hash = game.StateHash();
            effects["hit"].Sample(Hit, tick, 0, pieces);
            Assert.Equal(hash, game.StateHash());
            game.Step(0);
            baseline.Step(0);
            Assert.Equal(baseline.Score, game.Score);
        }
    }

    [Fact]
    public void ErrorsIncludePathsForAllBadFieldsAndBoundBothBurstAndOverlap()
    {
        string[] invalid = [
            "\"count\":4097", "\"life\":[3,2]", "\"life\":1.2", "\"interval\":0", "\"shape\":\"star\"",
            "\"radius\":-1", "\"width\":0", "\"height\":false", "\"angle\":[1]", "\"speed\":-0.1",
            "\"gravity\":1e500", "\"drag\":-2", "\"startSize\":-1", "\"endSize\":[3,-1]",
            "\"startColor\":\"#ff\"", "\"endColor\":false", "\"sizeCurve\":\"no\"",
            "\"colorCurve\":\"Linear\"", "\"rotation\":null", "\"spin\":{}", "\"solid\":\"hex\"",
            "\"clip\":\"a/fly\"", "\"region\":\"a/missing\"", "\"speling\":0"
        ];
        foreach (var field in invalid)
        {
            string name = field.Split('"')[1];
            string prefix = (name == "count" ? "" : "\"count\":2,") + (name == "life" ? "" : "\"life\":3,");
            var error = Assert.Throws<ParticleManifestException>(() => Read(prefix + field));
            Assert.Contains(error.Errors, e => e.Path.Contains("hit") && e.Path.EndsWith("." + name, StringComparison.Ordinal));
        }
        var many = Assert.Throws<ParticleManifestException>(() => Read("\"count\":0,\"life\":-1,\"rotation\":false"));
        Assert.Equal(3, many.ErrorCount);
        var high = Assert.Throws<ParticleManifestException>(() => Read("\"count\":3000,\"life\":2,\"interval\":1"));
        Assert.Contains("4096", high.Message);
        var catalog = Read("\"count\":1,\"life\":1");
        Assert.Contains("hit", Assert.Throws<ArgumentException>(() => catalog["hti"]).Message);
    }

    [Fact]
    public void RegionAndClipKeepScopeTintRotationAndPerGenerationAge()
    {
        var first = new ImageRegion(0, 0, 4, 4);
        var last = new ImageRegion(4, 0, 4, 4);
        var images = new SpriteImages([new SpriteImage("fx", "fx.png", "", new(8, 4, new byte[128]),
            new Dictionary<string, ImageRegion> { ["spark"] = first })
        {
            Clips = new Dictionary<string, ImageClip> { ["pop"] = new(60, false, [("a", first, 1), ("b", last, 1)]) }
        }]);
        var frame = new Frame2D { Images = images };
        var still = Read("""
            "count":1,"life":5,"rotation":90,"startSize":4,"region":"fx/spark","startColor":"#40102030"
            """, images)["hit"];
        var clip = Read("\"count\":1,\"interval\":2,\"life\":3,\"clip\":\"fx/pop\"", images)["hit"];
        Span<Particle> p = stackalloc Particle[2];
        frame.Begin(160, 90);
        using (frame.Group("actor", "weapon"))
        using (frame.Translate(12, 10))
        {
            still.Record(frame, p[..still.Sample(Hit, 10, 0, p)], 60);
            clip.Record(frame, p[..clip.Sample(Hit, 10, 0, p)], 60);
            frame.Rectangle(new(1, 2, 3, 4), System.Drawing.Color.White);
        }
        frame.End();
        Assert.Equal("actor", frame[0].Entity);
        Assert.Equal("hit", frame[0].Name);
        Assert.Equal("weapon", frame[3].Name);
        Assert.Equal(Shape.Sprite, frame[0].Kind);
        Assert.Equal("fx", frame[0].Image);
        Assert.Equal(new Rgba(64, 16, 32, 48), (Rgba)frame[0].Color);
        Assert.Equal(new Vector2(24, 28), Vector2.Transform(new Vector2(frame[0].Box.X, frame[0].Box.Y), frame[0].World));
        Assert.Equal("fx/pop", frame[1].Clip);
        Assert.Equal(1, frame[1].ClipIndex);
        Assert.Equal(4, frame[1].Source.X);
        Assert.Equal(0, frame[2].ClipIndex);
        var invalid = Assert.Throws<ParticleManifestException>(() =>
            Read("\"count\":1,\"life\":1,\"region\":\"fx/sprak\",\"clip\":\"fx/pup\"", images));
        Assert.Contains(invalid.Errors, e => e.Allowed?.Contains("fx/spark") == true);
        Assert.Contains(invalid.Errors, e => e.Allowed?.Contains("fx/pop") == true);
    }

    private sealed class Rooms : Simulation<bool>
    {
        public Rooms(string source) : base(60)
        {
            Components.RegisterResource<GameClock>("demo.clock");
            Components.RegisterResource<ParticleEmitter>("demo.fire", runtimeOnly: true);
            LoadScene(source);
            World.AddResource(new ParticleEmitter("hit", 0, default, 0, 17));
        }

        protected override IEnumerable<string> CarryResources => ["demo.clock", "demo.fire"];

        protected override void Update(bool change)
        {
            World.GetResource<GameClock>().Advance();
            if (change) RequestScene("next");
        }
    }

    [Fact]
    public void CarriedClockAndEmitterContinueAcrossScenesAndSnapshotCuts()
    {
        var rooms = SceneList.Parse("""
            {"format":1,"start":"here","scenes":{"here":"here.json","next":"next.json"}}
            """, _ => """
            {"format":1,"resources":{"demo.clock":{"scalePercent":30}},"entities":[]}
            """)!;
        var game = Simulation<bool>.FromScenes(rooms, json => new Rooms(json));
        var fx = Read("\"count\":1,\"life\":4,\"speed\":1")["hit"];
        Span<Particle> p = stackalloc Particle[1];
        game.World.SetResource(new ParticleEmitter("hit", 0, new(20, 0), 0, 777));
        for (int i = 1; i <= 14; i++)
        {
            game.Step(i == 5);
            if (i == 7) game.RestoreSnapshot(game.SaveSnapshot());
            var (tick, fraction) = game.World.GetResource<GameClock>().DrawTime(0);
            int count = fx.Sample(game.World.GetResource<ParticleEmitter>(), tick, fraction, p);
            Assert.Equal(i < 14 ? 1 : 0, count);
            if (count == 1) Assert.Equal(20 + .3f * i, p[0].Position.X, 4);
        }
        Assert.Equal("next", game.Scene);
    }

    [Fact]
    public void FileStructureEmitterAndBufferErrorsAreExplicit()
    {
        foreach (string source in new[] { "{", "[]", "{}", "{\"format\":2,\"effects\":{}}",
            "{\"format\":1,\"effects\":[],\"other\":1}", "{\"format\":1,\"effects\":{\"\":{}}}" })
            Assert.Throws<ParticleManifestException>(() => ParticleFiles.Parse(Encoding.UTF8.GetBytes(source)));
        Assert.Throws<ParticleManifestException>(() => Read("\"count\":1,\"life\":1,\"life\":2"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParticleEmitter("hit", 1, default, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParticleEmitter("hit", 0, new(float.NaN, 0), 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new ParticleList(0));
        var fx = Read("\"count\":2,\"life\":2")["hit"];
        Assert.Throws<ArgumentException>(() => fx.Sample(Hit, 8, 0, new Particle[1]));
        Assert.Throws<ArgumentOutOfRangeException>(() => fx.Sample(Hit, 8, double.NaN, new Particle[2]));
    }

    [Theory]
    [InlineData(false, 30)]
    [InlineData(true, 27)]
    public void RetentionKeepsFlameAndTailUntilTheFullWindowHasElapsed(bool stop, int alive)
    {
        var torch = Read("\"count\":3,\"life\":20,\"interval\":2")["hit"];
        var list = new ParticleList(8);
        var flame = new ParticleEmitter("hit", 0, default, -90, 57);
        Assert.True(list.TryAddContinuous(flame, retainTicks: 24));
        if (stop) list.Stop(0, 100);
        var dust = new ParticleEmitter("dust", 101, default, 180, 1);
        Assert.True(list.TryAddBurst(dust, retainTicks: 24));
        Assert.Equal(2, list.Count);
        Assert.Equal(alive, torch.Sample(list[0], 101, 0, new Particle[torch.Peak]));
        Assert.True(list.TryAddBurst(new("dust", 123, default, 180, 2), retainTicks: 24));
        Assert.Equal("hit", list[0].Name);
        Assert.True(list.TryAddBurst(new("dust", 124, default, 180, 3), retainTicks: 24));
        Assert.Equal(stop ? "dust" : "hit", list[0].Name);
        Assert.True(list.TryAddBurst(new("dust", 125, default, 180, 4), retainTicks: 24));
        Assert.DoesNotContain(Enumerable.Range(0, list.Count).Select(i => list[i]), e => e.Name == "dust" && e.StartTick == 101);
        Assert.Equal(3 + (stop ? 0 : 1), list.Count);
    }

    private sealed record SavedArt(ParticleEmitter Hit);

    private sealed class SceneGame : Simulation<int>
    {
        public SceneGame(string source) : base(60)
        {
            Components.Register<SavedArt>("demo.actor");
            Components.RegisterResource<ParticleEmitter>("demo.torch");
            Components.RegisterResource<ParticleList>("demo.hits");
            LoadScene(source);
        }

        protected override void Update(int input) { }
    }

    [Fact]
    public void SceneChecksNamesInsideAnEmitterResourceFieldAndListIncludingDefault()
    {
        const string item = """
            {"name":"hti","startTick":0,"position":{"x":1,"y":2},"direction":0,"seed":3}
            """;
        var scene = """
            {"format":1,"resources":{"demo.torch":ITEM,"demo.hits":{"capacity":2,"items":[ITEM]}},
             "entities":[{"id":"a","components":{"demo.actor":{"hit":ITEM}}}]}
            """.Replace("ITEM", item);
        var game = new SceneGame(scene);
        var names = new AssetNames("level.json", null, null, Read("\"count\":1,\"life\":5"));
        var errors = Assert.Throws<SceneLoadException>(() => names.Check(game.AssetReferences));
        Assert.Equal(3, errors.ErrorCount);
        Assert.All(errors.Errors, error =>
        {
            Assert.Equal("particle", error.Kind);
            Assert.Contains("hit", error.Allowed!);
        });
        Assert.Contains(errors.Errors, e => e.Path.EndsWith(".hit.name", StringComparison.Ordinal));
        Assert.Contains(errors.Errors, e => e.Path.Contains("demo.torch") && e.Path.EndsWith(".name", StringComparison.Ordinal));
        Assert.Contains(errors.Errors, e => e.Path.EndsWith(".items[0].name", StringComparison.Ordinal));
        var valid = new SceneGame(scene.Replace("hti", "hit"));
        names.Check(valid.AssetReferences);
        Assert.Equal(3, valid.AssetReferences.Count);
        var none = new SceneGame(scene.Replace(item, "{}").Replace("[{}]", "[]"));
        Assert.Empty(none.AssetReferences);
        Assert.Throws<SceneLoadException>(() => new SceneGame(scene.Replace("\"startTick\":0", "\"startTick\":-1")));
        Assert.Throws<SceneLoadException>(() => new SceneGame(scene.Replace(",\"y\":2", "")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RotatingPiecesAllocateOnlyTheMovingCameraScopes(bool nested)
    {
        var effect = Read("""
            "count":100,"interval":1,"life":20,"rotation":[1,300],"spin":[1,2],"speed":2
            """)["hit"];
        const int frames = 100;
        AllocationCheck.Zero(() =>
        {
            var frame = new Frame2D();
            var pieces = new Particle[effect.Peak];
            long Measure(bool particles)
            {
                // Runner activity can allocate on this thread during a long measurement.
                // Compare single-frame minima so a recurring allocation still counts in full.
                long minimum = long.MaxValue;
                for (int i = -8; i < frames; i++)
                {
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    frame.Begin(800, 450);
                    using (frame.Translate(i * .25f, -i))
                    using (nested ? frame.Translate(i, i * .5f) : null)
                    {
                        if (particles)
                        {
                            int count = effect.Sample(Hit, 1_000_000 + i, .5, pieces);
                            effect.Record(frame, pieces.AsSpan(0, count), 60);
                        }
                    }
                    frame.End();
                    long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
                    if (i >= 0) minimum = Math.Min(minimum, bytes);
                    Assert.Equal(particles ? 2000 : 0, frame.Count);
                }
                return minimum;
            }

            long baseline = Measure(false);
            long total = Measure(true);
            log.WriteLine($"Moving camera (nested={nested}) minimum per frame: {baseline} B empty, {total} B with 2000");
            return total - baseline;
        }, log.WriteLine);
    }

    [Fact]
    public void RotatedLayersKeepTheirParentStyleAndWorldThroughoutEachFrame()
    {
        var effect = Read("\"count\":1,\"life\":20")["hit"];
        var frame = new Frame2D();
        var other = new Frame2D();
        Particle[] pieces = [new(new(10, 20), 4, new(1, 2, 3), 90, 0)];
        for (int i = 0; i < 3; i++)
        {
            frame.Begin(800, 450);
            using (frame.Group("hero", smooth: i == 0, pixelated: i != 0))
            using (frame.Clip(new(2, 4, 50, 60)))
            using (frame.Translate(i, 4))
                effect.Record(frame, pieces, 60);
            var first = frame[0];
            var layer = first.Layer!;
            var world = first.World;
            var parent = layer.Parent;
            pieces[0] = pieces[0] with { Rotation = 180 };
            using (frame.Translate(100, 200))
                effect.Record(frame, pieces, 60);
            frame.End();
            other.Begin(800, 450);
            using (other.Translate(300, 400))
                effect.Record(other, pieces, 60);
            other.End();

            Assert.Same(layer, frame[0].Layer);
            Assert.Same(parent, layer.Parent);
            Assert.Equal(i == 0, layer.Smooth);
            Assert.Equal(i != 0, layer.Pixelated);
            Assert.Single(first.Clips());
            Assert.Equal(new Matrix3x2(0, 1, -1, 0, i, 4), world);
            Assert.Equal(world, first.World);
            Assert.Equal(new Matrix3x2(-1, 0, 0, -1, 100, 200), frame[1].World);
            Assert.Null(frame[1].Layer!.Smooth);
            Assert.Null(frame[1].Layer!.Pixelated);
            pieces[0] = pieces[0] with { Rotation = 90 };
        }
    }

    [Fact]
    public void TwoThousandMovingRotatedPiecesAllocateNothingAfterWarmup()
    {
        var fx = Read("""
            "count":100,"interval":1,"life":20,"shape":"circle","radius":12,
            "angle":[0,360],"speed":[0,2],"spin":[-5,5],"rotation":[0,360],
            "startSize":[1,3],"endSize":6,"endColor":"#ff800000"
            """)["hit"];
        const int repetitions = 100;
        AllocationCheck.Zero(() =>
        {
            var frame = new Frame2D();
            var pieces = new Particle[fx.Peak];
            long sampled = 0, recorded = 0, before = 0;
            int count = 0;
            for (int i = -8; i < repetitions; i++)
            {
                if (i == 0) { sampled = 0; recorded = 0; }
                long begin = Stopwatch.GetTimestamp();
                count = fx.Sample(Hit, 1_000_000 + i, .5, pieces);
                long middle = Stopwatch.GetTimestamp();
                frame.Begin(320, 180);
                fx.Record(frame, pieces, 60);
                frame.End();
                long end = Stopwatch.GetTimestamp();
                sampled += middle - begin;
                recorded += end - middle;
                if (i == -1) before = GC.GetAllocatedBytesForCurrentThread();
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(2000, count);
            Assert.Equal(2000, frame.Count);
            Assert.Equal("hit", frame[1999].Name);
            log.WriteLine($"2000/tick: sample {sampled * 1000d / Stopwatch.Frequency / repetitions:F4} ms, " +
                $"record {recorded * 1000d / Stopwatch.Frequency / repetitions:F4} ms, {bytes / repetitions} B");
            return bytes;
        }, log.WriteLine);
    }
}
