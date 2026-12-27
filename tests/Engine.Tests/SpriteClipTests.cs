using System.Diagnostics;
using System.Drawing;
using System.Numerics;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Engine.Rendering;
using Engine.TwoD;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class SpriteClipTests(ITestOutputHelper log) : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string Manifest => Path.Combine(root.FullName, "images.json");
    private string Scene => Path.Combine(root.FullName, "level.json");
    public void Dispose() => root.Delete(true);

    private const string Grid = """
        "grid":{"width":2,"height":3},
        "regions":{"idle":{"x":1,"y":0,"width":1,"height":1}}
        """;
    private const string Run = """
        "clips":{"run":{"fps":7,"loop":true,"frames":[{"from":0,"to":3}]}}
        """;

    private ImageProfile Sheet(string data, int width = 8, int height = 6)
    {
        File.WriteAllBytes(Path.Combine(root.FullName, "sheet.png"),
            PngFixture.Image(PngFixture.Header(width, height), new byte[(1 + 4 * width) * height]));
        File.WriteAllText(Manifest, """{"format":1,"images":{"hero":{"file":"sheet.png",""" + data + "}}}");
        return new(Manifest);
    }

    private sealed class Position { public long Start { get; set; } }

    private sealed class Actor : Simulation<Input>
    {
        public long Start => World.Read<Position>()[0].Start;

        public Actor(string scene, int rate = 60) : base(rate)
        {
            Components.Register<Position>("test.pose");
            LoadScene(scene);
        }

        protected override void Update(Input input)
        {
            if (input.Right) World.Read<Position>()[0].Start = Tick;
        }
    }

    private static string Pose(long start) =>
        """{"format":1,"resources":{},"entities":[{"id":"player","components":{"test.pose":{"start":""" + start + "}}}]}";

    private GameCli<Actor, Input> Game(ImageProfile images, int rate = 60, Action<Actor, Frame2D>? draw = null)
    {
        File.WriteAllText(Scene, Pose(0));
        return new()
        {
            DefaultScene = Scene,
            Load = path => new(File.ReadAllText(path), rate),
            Inspect = (game, _) => game.StateHash(),
            Images = images,
            DrawFrame = draw,
            Play = (_, _) => throw new Exception("Unexpected window")
        };
    }

    private int lineLength;

    [Fact]
    public void DiscoveryAndSuggestionsWorkBeforeAddingAnimation()
    {
        var cli = Game(Sheet("\"regions\":{}"));
        Assert.Contains("--clip", Read(cli, "--help")["commands"]!["images"]!.ToJsonString());
        var schema = Read(cli, "describe")["images"]!.ToJsonString();
        Assert.Contains("\"grid\"", schema);
        Assert.Contains("\"clips\"", schema);
        var error = Read(cli, "images --name herp", 2)["errors"]![0]!;
        Assert.Equal("hero", (string?)error["allowed"]![0]);
        Assert.Equal(1, (int)error["allowedCount"]!);
    }

    [Fact]
    public void MaximumClipPagesThroughEveryCellInOrder()
    {
        var ranges = Enumerable.Repeat(new { from = 0, to = 4095 }, 16);
        var cli = Game(Sheet("""
            "grid":{"width":1,"height":1},"clips":
            """ + GameJson.Write(new { run = new { fps = 60, loop = true, frames = ranges } }), 64, 64));
        const string query = "--name hero --clip run";
        var page = Read(cli, "images " + query);
        log.WriteLine($"65536 frames: {lineLength} chars in first page");
        Assert.Equal(100, page["frames"]!.AsArray().Count);
        int seen = 0;
        while (true)
        {
            Assert.Equal(seen, (int)page["from"]!);
            Assert.Equal(100, (int)page["limit"]!);
            foreach (var row in page["frames"]!.AsArray())
            {
                Assert.Equal(seen, (int)row!["index"]!);
                Assert.Equal((seen % 4096).ToString(), (string?)row["region"]);
                Assert.Equal(seen++, (int)row["startTick"]!);
            }
            Assert.Equal(65536 - seen, (int)page["remaining"]!);
            if (page["next"] == null) break;
            Assert.Equal($"{query} --from {seen} --limit 100", (string?)page["next"]);
            page = Read(cli, "images " + (string?)page["next"]);
        }
        Assert.Equal(65536, seen);
        Assert.False(page.AsObject().ContainsKey("next"));
        var beyond = Read(cli, "images " + query + " --from 70000");
        Assert.Empty(beyond["frames"]!.AsArray());
        Assert.False(beyond.AsObject().ContainsKey("next"));
    }

    private JsonNode Read(GameCli<Actor, Input> game, string args, int code = 0) => Read(game, args.Split(' '), code);

    private JsonNode Read(GameCli<Actor, Input> game, string[] args, int code = 0)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        int result = game.Run(args, output, error);
        Assert.True(result == code, $"{string.Join(' ', args)} returned {result} {error}");
        var line = (code == 0 ? output : error).ToString().TrimEnd();
        lineLength = line.Length;
        Assert.DoesNotContain('\n', line);
        return JsonNode.Parse(line)!;
    }

    [Fact]
    public void NonSquareGridUsesRowsAndCoexistsWithNamedRegions()
    {
        var images = Sheet(Grid + "," + Run);
        var cli = Game(images);
        var entry = Read(cli, "images")["images"]![0]!;
        Assert.Equal(8, (int)entry["grid"]!["count"]!);
        Assert.Single(entry["regions"]!.AsObject());
        Assert.Equal(4, (int)entry["clips"]!["run"]!["count"]!);
        var lookup = images.Load().Entries.Single().Regions;
        for (int i = 0; i < 8; i++) Assert.Equal(new ImageRegion(i % 4 * 2, i / 4 * 3, 2, 3), lookup[i.ToString()]);
        Assert.Equal(new ImageRegion(1, 0, 1, 1), lookup["idle"]);
        var desc = Read(cli, "describe");
        Assert.Contains("--clip", desc["commands"]!["images"]!.ToJsonString());
        Assert.Contains("\"clips\"", desc["images"]!.ToJsonString());
    }

    [Theory]
    [InlineData(3, 1, 8, 6)]
    [InlineData(1, 4, 8, 6)]
    [InlineData(0, 3, 8, 6)]
    [InlineData(2, -1, 8, 6)]
    [InlineData(1, 1, 65, 64)]
    public void InvalidGridIsRejected(int width, int height, int w, int h)
    {
        var profile = Sheet($"\"grid\":{{\"width\":{width},\"height\":{height}}}", w, h);
        var error = Read(Game(profile), "validate", 2);
        Assert.StartsWith("$.images['hero'].grid", (string?)error["errors"]![0]!["path"]);
        Assert.NotEqual("Unknown field.", (string?)error["errors"]![0]!["message"]);
    }

    [Fact]
    public void MixedFramesExpandInOrderAndNonLoopingPlaybackHoldsTheLastPose()
    {
        var images = Sheet(Grid + "," + """
            "clips":{"land":{"fps":12,"loop":false,
                "frames":["idle",{"region":"2","duration":3},{"from":3,"to":4,"duration":2}]}}
            """);
        var cli = Game(images);
        var manifest = Read(cli, "images --name hero --clip land");
        var rows = manifest["frames"]!.AsArray();
        Assert.Equal(new[] { "idle", "2", "3", "4" }, rows.Select(r => (string)r!["region"]!));
        Assert.Equal(new[] { 0, 5, 20, 30 }, rows.Select(r => (int)r!["startTick"]!));
        Assert.Equal(8, (int)manifest["lengthUnits"]!);
        Assert.Equal(40, (int)manifest["lengthTicks"]!);
        var page = Read(cli, "images --name hero --clip land --from 1 --limit 2");
        Assert.Equal(1, (int)page["remaining"]!);
        Assert.Equal(new[] { 1, 2 }, page["frames"]!.AsArray().Select(f => (int)f!["index"]!));
        var clip = images.Load().GetClip("hero/land");
        Assert.False(clip.Finished(39, 60));
        Assert.True(clip.Finished(40, 60));
        Assert.Equal(3, clip.IndexAt(39, 60));
        Assert.Equal(3, clip.IndexAt(200, 60));
        Assert.Equal(new ImageRegion(0, 3, 2, 3), clip[3].Source);
    }

    [Fact]
    public void NamedRegionsWorkWithoutAGridAndMisspelledClipDrawsIdentifyTheCommand()
    {
        const string named = """
            "regions":{"idle":{"x":1,"y":0,"width":1,"height":1}},
            "clips":{"run":{"fps":7,"loop":true,"frames":["idle"]}}
            """;
        var images = Sheet(named);
        var cli = Game(images, draw: (g, f) =>
        {
            f.Begin(32, 32);
            using var group = f.Group(entity: "player");
            f.SpriteClip("hero/run", g.Tick, g.TickRate, new(0, 0, 32, 32));
            f.SpriteClip("hero/rum", g.Tick, g.TickRate, new(0, 0, 32, 32));
        });
        Read(cli, "validate");
        var bad = Read(cli, "frame", 3);
        Assert.Equal(1, (int)bad["index"]!);
        Assert.Equal("player", (string?)bad["entity"]);
        Assert.Equal("hero/rum", (string?)bad["image"]);
        Assert.Equal("hero/run", (string?)bad["allowed"]![0]);
        Assert.Equal(1, (int)bad["allowedCount"]!);
        var error = Read(cli, "images --name herp", 2)["errors"]![0]!;
        Assert.Equal("--name", (string?)error["path"]);
        Assert.Equal("hero", (string?)error["allowed"]![0]);
        var range = Sheet(named.Replace("[\"idle\"]", "[{\"from\":0,\"to\":0}]"));
        Assert.Contains("frames[0]", (string?)Read(Game(range), "validate", 2)["errors"]![0]!["path"]);
    }

    [Fact]
    public void ValidationReportsBadNamesRangesDurationsAndConflictsBeforePlay()
    {
        var profile = Sheet(Grid + "," + """
            "clips":{
              "idle":{"fps":1,"loop":false,"frames":["1"]},
              "7":{"fps":0,"loop":true,"frames":[]},
              "bad":{"fps":-1,"loop":0,"frames":["idel",{"region":"1","duration":0},
                      {"from":2,"to":1},{"from":0,"to":8},{"region":"2","duration":-1}]}}
            """);
        var cli = Game(profile);
        var errors = Read(cli, "validate", 2)["errors"]!.AsArray();
        var paths = errors.ToDictionary(e => ((string)e!["path"]!).Replace("$.images['hero'].clips", ""));
        foreach (string path in new[] { "['idle']", "['7']", "['7'].fps", "['7'].frames", "['bad'].fps", "['bad'].loop",
            "['bad'].frames[1].duration", "['bad'].frames[2].to", "['bad'].frames[3].to", "['bad'].frames[4].duration" })
            Assert.Contains(path, paths.Keys);
        Assert.Equal("idle", (string?)paths["['bad'].frames[0]"]!["allowed"]![0]);
        Assert.True(JsonNode.DeepEquals(errors, Read(cli, "play", 2)["errors"]));
        var conflict = Sheet(Grid.Replace("idle", "0"));
        Assert.Contains("regions['0']", (string?)Read(Game(conflict), "validate", 2)["errors"]![0]!["path"]);
    }

    [Fact]
    public void ClipQueryUsesExactUnitsAndFlagsUnseenCells()
    {
        var cli = Game(Sheet(Grid + "," + Run));
        var clip = Read(cli, "images --name hero --clip run");
        Assert.Equal(60, (int)clip["tickRate"]!);
        Assert.Equal(4, (int)clip["lengthUnits"]!);
        Assert.Equal(35, (int)clip["lengthTicks"]!);
        var frames = clip["frames"]!.AsArray();
        Assert.Equal(new[] { 0, 9, 18, 26 }, frames.Select(f => (int)f!["startTick"]!));
        Assert.Equal(new[] { 0, 1, 2, 3 }, frames.Select(f => (int)f!["startUnits"]!));
        Read(cli, "images --clip run", 2);
        var wrong = Read(cli, "images --name hero --clip rum", 2);
        Assert.Equal("run", (string?)wrong["errors"]![0]!["allowed"]![0]);
        cli = Game(Sheet(Grid + "," + Run.Replace("\"fps\":7", "\"fps\":144")), 30);
        clip = Read(cli, "images --name hero --clip run");
        Assert.Equal(30, (int)clip["tickRate"]!);
        Assert.Equal(new[] { false, true, true, true }, clip["frames"]!.AsArray().Select(f => (bool)f!["skipped"]!));
    }

    [Fact]
    public void ExactClockAgreesWithRationalTimeAndAnimator()
    {
        foreach (int fps in new[] { 7, 12, 24, 60, 144 })
        foreach (bool loop in new[] { true, false })
        foreach (int[] durations in new[] { new[] { 1 }, [1, 1, 1, 1], [2, 4, 1, 2] })
        {
            var definition = new { fps, loop, frames = durations.Select((duration, i) => new { region = i.ToString(), duration }) };
            var clip = Sheet(Grid + ",\"clips\":" + GameJson.Write(new { run = definition })).Load().GetClip("hero/run");
            foreach (int rate in new[] { 30, 50, 60 })
            {
                var animator = new Animator2D(rate);
                animator.Play(new AnimationClip2D(fps, durations.Select((d, i) => new SpriteFrame(i, d)).ToArray(), loop ? 0 : null));
                void Check(long tick)
                {
                    BigInteger time = (BigInteger)tick * fps;
                    long period = durations.Sum() * rate;
                    bool done = !loop && time >= period;
                    if (loop) time %= period;
                    int expected = 0;
                    while (expected < durations.Length - 1 && time >= durations[expected] * rate)
                        time -= durations[expected++] * rate;
                    Assert.Equal(expected, clip.IndexAt(tick, rate));
                    Assert.Equal(done, clip.Finished(tick, rate));
                }
                for (int i = 0; i < 360; i++)
                {
                    Check(i);
                    Assert.Equal(animator.Index, clip.IndexAt(i, rate));
                    Assert.Equal(animator.Finished, clip.Finished(i, rate));
                    animator.Advance();
                }
                Check(5_000_000_001);
                Check(long.MaxValue);
            }
            Assert.Throws<ArgumentOutOfRangeException>(() => clip.IndexAt(-1, 60));
            Assert.Throws<ArgumentOutOfRangeException>(() => clip.Finished(-1, 60));
            Assert.Throws<ArgumentOutOfRangeException>(() => clip.IndexAt(0, 0));
        }
    }

    private static void Draw(Actor game, Frame2D frame)
    {
        frame.Begin(32, 32);
        frame.SpriteClip("hero/run", game.Tick - game.Start, game.TickRate, new(0, 0, 32, 32),
            flipX: true, flipY: true, tint: Color.Lime);
    }

    [Fact]
    public void ActualFrameMatchesQueryAtExactRepeatBoundariesAndBillionsOfTicks()
    {
        foreach (var (rate, fps) in new[] { (60, 7), (30, 144) })
        {
            var cli = Game(Sheet(Grid + "," + Run.Replace("\"fps\":7", $"\"fps\":{fps}")), rate, Draw);
            var rows = Read(cli, "images --name hero --clip run")["frames"]!.AsArray();
            long[] edges = [35, 69, 103, 138, 5_000_000_000L, 9_000_000_001L];
            foreach (long tick in edges.SelectMany(n => new[] { n - 1, n, n + 1 }).Concat(Enumerable.Range(0, 36).Select(n => (long)n)))
            {
                File.WriteAllText(Scene, Pose(-tick));
                var cmd = Read(cli, "frame --detail true")["commands"]![0]!;
                int index = (int)((BigInteger)tick * fps % (4 * rate) / rate);
                Assert.Equal("hero/run", (string?)cmd["clip"]);
                Assert.Equal(index, (int)cmd["clipIndex"]!);
                Assert.Equal(index.ToString(), (string?)rows[index]!["region"]);
                Assert.True(JsonNode.DeepEquals(rows[index]!["source"], cmd["source"]));
                Assert.Equal(index * 2, (int)cmd["source"]!["x"]!);
                Assert.True((bool)cmd["flipX"]! && (bool)cmd["flipY"]!);
                Assert.Equal("#FF00FF00", (string?)cmd["color"]);
                if (rate == 60 && edges.Take(4).Contains(tick)) Assert.Equal(0, index);
                if (rate == 60 && edges.Take(4).Contains(tick + 1)) Assert.Equal(3, index);
            }
        }
    }

    [Fact]
    public void ComponentClockSurvivesSnapshotsReplayAndWatchedSceneEdits()
    {
        var images = Sheet(Grid + "," + Run);
        var cli = Game(images, 60, Draw);
        var writer = new StringWriter();
        var watch = new SceneWatch<Actor, Input>(Scene, 0, (s, _) => new(s), writer, out var game);
        for (int i = 0; i < 28; i++)
        {
            var input = new Input(i == 8);
            game.Step(input);
            watch.Recording.Append(input);
        }
        Assert.Equal(8, game.Start);
        var saved = game.SaveSnapshot();
        var hash = game.StateHash();
        var display = new Frame2D { Images = images.Load() };
        int Index()
        {
            Draw(game, display);
            display.End();
            return display[0].ClipIndex;
        }
        Assert.Equal(2, Index());
        game.Step(new(true));
        Assert.Equal(0, Index());
        game.RestoreSnapshot(saved);
        Assert.Equal(hash, game.StateHash());
        Assert.Equal(2, Index());
        var path = Path.Combine(root.FullName, "inputs.json");
        using (var stream = File.Create(path)) new Replay<Input>(watch.Recording.Segments.ToArray()).Write(stream);
        var replay = Read(cli, ["frame", "--replay", path, "--detail", "true"]);
        Assert.Equal(2, (int)replay["commands"]![0]!["clipIndex"]!);
        var prev = game;
        File.WriteAllText(Scene, Pose(3));
        // Polling advances a simulated clock. The file read still needs a real worker.
        var wait = Stopwatch.StartNew();
        long now = 0;
        while (game == prev)
        {
            Assert.True(wait.Elapsed < TimeSpan.FromSeconds(10), "No watched scene replacement");
            watch.Pump(now += 200, (g, _) => game = g);
            Thread.Sleep(1);
        }
        Assert.NotSame(prev, game);
        Assert.Equal(hash, game.StateHash());
        Assert.Equal(2, Index());
        Assert.Equal(hash, (string?)Read(cli, ["run", "--replay", path])["state"]);
    }

    [Fact]
    public void LargeGridReportsShortSuggestionsAndTotalCounts()
    {
        const string grid = """
            "grid":{"width":1,"height":1},"regions":{"swing":{"x":0,"y":0,"width":1,"height":1}}
            """;
        var images = Sheet(grid + "," + Run, 40, 25);
        var cli = Game(images, draw: (_, f) =>
        {
            f.Begin(32, 32);
            f.SpriteRegion("hero/swng", new(0, 0, 32, 32));
        });
        var result = Read(cli, "images");
        int summaryLength = lineLength;
        var bad = Read(cli, "frame", 3);
        Assert.Equal(1000, (int)result["images"]![0]!["grid"]!["count"]!);
        Assert.Equal(1002, (int)bad["allowedCount"]!);
        Assert.Equal("hero/swing", (string?)bad["allowed"]![0]);
        Assert.Equal(20, bad["allowed"]!.AsArray().Count);
        log.WriteLine($"1000 cells: images {summaryLength}, bad region {lineLength} chars");
        var many = string.Join(",", Enumerable.Repeat("\"swng\"", 25));
        var invalid = Sheet(grid + ",\"clips\":{\"bad\":{\"loop\":false,\"fps\":7,\"frames\":[" + many + "]}}", 40, 25);
        var problem = Read(Game(invalid), "validate", 2);
        Assert.Equal(25, (int)problem["errorCount"]!);
        Assert.Equal(20, problem["errors"]!.AsArray().Count);
        Assert.Equal(1001, (int)problem["errors"]![0]!["allowedCount"]!);
        Assert.Equal("swing", (string?)problem["errors"]![0]!["allowed"]![0]);
    }

    [Fact]
    public void RecordingAThousandClipsReusesTheCommandBuffer()
    {
        var images = Sheet(Grid + "," + Run).Load();
        foreach (bool animate in new[] { false, true })
        {
            AllocationCheck.Zero(() =>
            {
                var frame = new Frame2D { Images = images };
                void Record(int tick)
                {
                    frame.Begin(640, 480);
                    RectangleF box = new(0, 0, 8, 8);
                    for (int i = 0; i < 1000; i++)
                    {
                        if (animate) frame.SpriteClip("hero/run", tick + i, 60, box);
                        else frame.SpriteRegion("hero/1", box);
                    }
                    frame.End();
                }
                for (int i = 0; i < 50; i++) Record(i);
                long start = Stopwatch.GetTimestamp();
                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 200; i++) Record(i);
                long delta = GC.GetAllocatedBytesForCurrentThread() - before;
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds / 200;
                log.WriteLine($"1000 sprites, animate={animate}: {ms:F4} ms/frame, {delta} bytes over 200 frames");
                return delta;
            }, log.WriteLine, $"(animate={animate})");
        }
    }
}
