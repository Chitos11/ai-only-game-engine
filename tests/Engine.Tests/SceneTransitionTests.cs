using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Cli;
using Xunit.Abstractions;

namespace Engine.Tests;

public sealed class SceneTransitionTests(ITestOutputHelper log)
{
    private sealed record Door([property: SceneReference] string Target);
    private sealed class Score
    {
        public int Total { get; set; }
        public List<List<int>> History { get; set; } = [[7]];
    }
    private sealed record Visit(long Entered);
    private sealed class Game : Simulation<int>
    {
        public bool FailSetup, FailBind;
        public bool End;
        private readonly string _carry;
        private Score _score = null!;
        public int Total => _score.Total;
        public Score Bound => _score;
        public uint Draw => World.GetResource<RandomStreams>().GetStream("test").NextUInt32();

        public Game(string text, string carry) : base(60)
        {
            _carry = carry;
            Components.Register<Door>("game.door");
            Components.RegisterResource<Score>("game.score");
            Components.RegisterResource<Visit>("game.visit", runtimeOnly: true);
            RandomStreams.Register(Components);
            LoadScene(text);
            World.AddResource(new RandomStreams(123));
        }

        public override bool Finished => End;
        protected override IEnumerable<string> CarryResources => [_carry];
        protected override void PrepareScene()
        {
            World.AddResource(new Visit(Tick));
            if (FailSetup || FailBind)
            {
                World.GetResource<Score>().History[0].Add(99);
                _ = Draw;
            }
            if (FailSetup) throw new InvalidOperationException("setup");
        }

        protected override void OnRestored()
        {
            _score = World.GetResource<Score>();
            if (FailBind && Scene == "one") throw new InvalidOperationException("bind");
        }

        protected override void Update(int input)
        {
            _score.Total++;
            _ = Draw;
            if (input == 0) return;
            string target = World.Read<Door>()[0].Target;
            RequestScene(target);
            RequestScene(input switch { 2 => "result", 3 => "missing", _ => target });
            // A second system must still see the departing world.
            if (target != World.Read<Door>()[0].Target) throw new Exception("Early transition");
            _score.Total += 9;
            _score.History[0][0]++;
        }
    }

    private static Game New(string? start = null, string carry = "game.score", int entities = 1)
    {
        const string list = """
            {"format":1,"start":"title","scenes":{"title":"one","one":"two","two":"result","result":"title"}}
            """;
        string Read(string target) => GameJson.Write(new
        {
            format = 1,
            resources = new Dictionary<string, Score> { ["game.score"] = new() { Total = target == "one" ? 0 : 50 } },
            entities = Enumerable.Range(0, target == "two" ? entities : 1).Select(i => new
            {
                id = target + i, components = new Dictionary<string, Door> { ["game.door"] = new(target) }
            })
        });
        return Game.FromScenes(SceneList.Parse(list, Read)!, json => new Game(json, carry), start);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a")]
    public void WatchReplaysTheLatestListAndEveryRoomAsOneRecording(string? start)
    {
        using var files = new Rooms();
        string list = files.Write("list.json", """
            {"format":1,"start":"a","scenes":{"a":"a.json","b":"b.json"}}
            """);
        static string Room(int value, string target) => GameJson.Write(new
        {
            format = 1,
            resources = new Dictionary<string, Score> { ["game.score"] = new() { Total = value } },
            entities = new[] { new { id = "exit", components = new Dictionary<string, Door> { ["game.door"] = new(target) } } }
        });
        files.Write("a.json", Room(1, "b"));
        files.Write("b.json", Room(2, "a"));
        using var output = new StringWriter();
        var watch = new SceneWatch<Game, int>(list, 0, (text, _) => new(text, "game.score"), output, out var game,
            validate: null, start: start, profile: null, watchImages: false, sounds: null, draw: null);
        int[] inputs = [0, 1, 0];
        foreach (int input in inputs) { game.Step(input); watch.Recording.Append(input); }
        Assert.Equal("b", game.Scene);
        long time = 0;
        void Edit(string name, string text, bool ok = true)
        {
            var current = game;
            var tape = watch.Recording;
            files.Write(name, text);
            output.GetStringBuilder().Clear();
            var limit = Stopwatch.StartNew();
            while (output.GetStringBuilder().Length == 0)
            {
                Assert.True(limit.Elapsed < TimeSpan.FromSeconds(10));
                watch.Pump(time += 150, (g, _) => game = g);
                Thread.Sleep(1);
            }
            var result = JsonNode.Parse(output.ToString())!;
            Assert.Equal(ok, (bool)result["ok"]!);
            Assert.Contains(name, result["changedFiles"]!.ToString());
            if (!ok)
            {
                Assert.Equal(name, (string?)result["file"]);
                Assert.Same(current, game);
                Assert.Same(tape, watch.Recording);
                return;
            }
            Assert.True((bool)result["replayed"]!);
            var expected = Game.FromScenes(SceneQuery.List(list)!, json => new Game(json, "game.score"), start);
            foreach (int input in inputs) expected.Step(input);
            Assert.Equal(expected.StateHash(), game.StateHash());
            Assert.Equal(expected.Scenes!.Hash, watch.Metadata.SceneHash);
            Assert.Equal(expected.StartScene, watch.Metadata.StartScene);
            Assert.Equal(inputs.Length, watch.Recording.Ticks);
        }
        Edit("a.json", Room(7, "b"));
        Edit("b.json", Room(9, "b"));
        Edit("a.json", Room(7, "typo"), false);
        Edit("a.json", Room(8, "b"));
        files.Write("c.json", Room(12, "a"));
        Edit("list.json", """{"format":1,"start":"c","scenes":{"a":"a.json","b":"b.json","c":"c.json"}}""");
        Assert.Equal(start == null ? "a" : "b", game.Scene);
        Edit("c.json", Room(4, "b"));
        Edit("list.json", """{"format":1,"start":"b","scenes":{"b":"b.json","c":"missing.json"}}""", false);
        Edit("list.json", """{"format":1,"start":"b","scenes":{"b":"b.json","c":"c.json"}}""", start == null);
        if (start != null)
            Edit("list.json", """{"format":1,"start":"b","scenes":{"a":"a.json","b":"b.json"}}""");
        Assert.Equal("b", game.Scene);
        string path = files.PathOf("record.json");
        using (var file = File.Create(path))
            new Replay<int>(watch.Recording.Segments.ToArray(), watch.Metadata).Write(file);
        var cli = new GameCli<Game, int>
        {
            DefaultScene = list, Load = _ => throw new Exception(),
            LoadSceneText = (json, _) => new Game(json, "game.score"), Inspect = (g, _) => g.StateHash()
        };
        var replay = new StringWriter();
        Assert.Equal(0, cli.Run(["run", "--replay", path], replay, output));
        Assert.Equal(game.StateHash(), (string?)JsonNode.Parse(replay.ToString())!["state"]);
    }

    private sealed class Rooms : IDisposable
    {
        private readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
        public string PathOf(string name) => Path.Combine(dir.FullName, name);
        public string Write(string name, string text)
        {
            File.WriteAllText(PathOf(name), text);
            return PathOf(name);
        }
        public void Dispose() => dir.Delete(true);
    }

    [Fact]
    public void RepeatedRunsAndRestoresMatchEveryTickOnBothSidesOfTransitions()
    {
        var game = New();
        var repeated = New();
        var random = new RandomStreams(123).GetStream("test");
        List<Game> resumed = [];
        string[] names = ["title", "one", "two", "result"];
        for (int tick = 0; tick <= 11; tick++)
        {
            Assert.Equal(tick, game.Tick);
            Assert.Equal(names[tick / 3], game.Scene);
            Assert.Equal(tick / 3 * 3, game.SceneStartTick);
            Assert.Equal(game.SceneStartTick, game.World.GetResource<Visit>().Entered);
            Assert.Equal(tick + tick / 3 * 9, game.Total);
            var copy = New();
            copy.RestoreSnapshot(game.SaveSnapshot());
            resumed.Add(copy);
            uint expected = random.NextUInt32();
            Assert.Equal(expected, game.Draw);
            var old = game.World.Entities[0];
            var hash = game.StateHash();
            bool change = tick % 3 == 2;
            game.Step(change ? 1 : 0);
            if (change) Assert.NotSame(old, game.World.Entities[0]);
            foreach (var other in resumed.Append(repeated))
            {
                Assert.Equal(expected, other.Draw);
                Assert.Equal(hash, other.StateHash());
                other.Step(change ? 1 : 0);
            }
            random.NextUInt32();
        }
        Assert.Equal("title", game.Scene);
        Assert.Equal(48, game.Total);
    }

    [Fact]
    public void RequestAtZeroRestartFinishedAndInvalidState()
    {
        var game = New("two");
        string start = game.StateHash();
        Assert.Equal(50, game.Total);
        game.Step(1);
        Assert.Equal("result", game.Scene);
        Assert.Equal(1, game.SceneStartTick);
        Assert.Equal(60, game.Total);
        game.End = true;
        game.Step(1);
        Assert.Equal(1, game.Tick);
        game.End = false;
        Assert.True(game.RestartScenes());
        Assert.Equal(start, game.StateHash());
        Assert.Equal("two", game.Scene);
        var node = JsonNode.Parse(game.SaveSnapshot())!;
        node["sceneStartTick"] = 1;
        Assert.Throws<InvalidDataException>(() => game.RestoreSnapshot(System.Text.Encoding.UTF8.GetBytes(node.ToJsonString())));
        Assert.Equal(start, game.StateHash());
        Assert.Contains("unknown.score", Assert.Throws<InvalidDataException>(() => New(carry: "unknown.score")).Message);
    }

    [Theory]
    [InlineData(1, "setup")]
    [InlineData(1, "bind")]
    [InlineData(2, "result")]
    [InlineData(3, "missing")]
    public void FailurePreservesTheLastSystemAndRebindsTheOriginalWorld(int request, string reason)
    {
        var game = New();
        game.Step(0);
        var original = game.World;
        var score = game.Bound;
        var rng = original.GetResource<RandomStreams>();
        var expected = New();
        expected.Step(0);
        expected.Step(0);
        if (request == 1)
        {
            expected.Bound.Total += 9;
            expected.Bound.History[0][0]++;
        }
        game.FailSetup = reason == "setup";
        game.FailBind = reason == "bind";
        var ex = Assert.Throws<InvalidOperationException>(() => game.Step(request));
        Assert.Contains(reason, ex.Message);
        if (request == 3) Assert.Contains("two", ex.Message);
        Assert.Equal(2, Game.FailedTick(ex));
        Assert.Same(original, game.World);
        Assert.Equal("title", game.Scene);
        Assert.Equal(0, game.SceneStartTick);
        Assert.Equal(1, game.Tick);
        Assert.Same(score, game.Bound);
        Assert.Same(rng, game.World.GetResource<RandomStreams>());
        Assert.Equal(expected.Total, game.Total);
        Assert.Equal(expected.Bound.History[0], score.History[0]);
        Assert.Equal(expected.Draw, game.Draw);
        game.FailBind = game.FailSetup = false;
        game.Step(1);
        Assert.Equal(expected.Total + 10, game.Total);
        Assert.Equal("one", game.Scene);
    }

    [Fact]
    public void CarriedResourcesAreIndependentDeepCopiesOnSuccess()
    {
        var game = New();
        var score = game.Bound;
        var rng = game.World.GetResource<RandomStreams>();
        game.Step(1);
        Assert.NotSame(score, game.Bound);
        Assert.NotSame(rng, game.World.GetResource<RandomStreams>());
        Assert.Equal(10, game.Total);
        Assert.Equal(score.History[0], game.Bound.History[0]);
        game.Bound.History[0].Add(77);
        Assert.Equal([8], score.History[0]);
        Assert.Equal(rng.GetStream("test").NextUInt32(), game.Draw);
    }

    [Fact]
    public void PrefabDoorDiagnosticsPointAtTheDefinition()
    {
        const string list = """{"format":1,"start":"title","scenes":{"title":"a.json"}}""";
        const string scene = """
            {"format":1, "resources":{"game.score":{"total":0}},
             "prefabs":{"exit":{"components":{"game.door":{"target":"nowhere"}}}},
             "entities":[{"id":"first","prefab":"exit"},{"id":"second","prefab":"exit"}]}
            """;
        var error = Assert.Throws<SceneLoadException>(() =>
            Game.FromScenes(SceneList.Parse(list, _ => scene)!, json => new Game(json, "game.score")));
        var bad = Assert.Single(error.Errors);
        Assert.Equal("title", bad.Scene);
        Assert.Equal("$.prefabs['exit'].components['game.door'].target", bad.Path);
    }

    [Fact]
    public void MusicFollowsStateAndOnlyUpdatesEmitEntrySounds()
    {
        var game = New();
        var sounds = new SoundProfile<Game, int>("unused", ["door"], _ => (_, _) => { })
        {
            Music = g => g.Scene == "result" ? null : g.Scene,
            OnEnter = (previous, g, emit) =>
            {
                Assert.Equal("title", previous);
                Assert.Equal("one", g.Scene);
                emit("door");
            }
        };
        var track = sounds.Start(game);
        Assert.Equal("title", track.Music);
        Assert.Empty(track.Collect());
        game.Step(1);
        Assert.Equal("door", Assert.Single(track.Collect()));
        Assert.Equal("one", track.Music);
        Assert.Empty(track.Collect());
        var snapshot = game.SaveSnapshot();
        game.RestartScenes();
        track = sounds.Start(game);
        Assert.Empty(track.Collect());
        Assert.Equal("title", track.Music);
        game.RestoreSnapshot(snapshot);
        track = sounds.Start(game);
        Assert.Empty(track.Collect());
        Assert.Equal("one", track.Music);
        Assert.Null(sounds.Start(New("result")).Music);
        var corrupt = new SoundProfile<Game, int>("unused", ["door"], _ => (_, _) => { })
        {
            Music = g => { g.Bound.Total++; return "one"; }
        };
        Assert.Contains("state", Assert.ThrowsAny<Exception>(() => corrupt.Start(game)).ToString());
    }

    [Theory]
    [InlineData(1, false, false)]
    [InlineData(2, true, false)]
    [InlineData(3, false, true)]
    [InlineData(60, false, false)]
    public void WindowDetectsMusicMutationsAtGuardTicks(int tick, bool transition, bool finish)
    {
        var game = New();
        var profile = new SoundProfile<Game, int>("unused", [], _ => (_, _) => { })
        {
            Music = g =>
            {
                if (g.Tick == tick) ++g.Bound.Total;
                return g.Scene;
            }
        };
        var session = profile.Start(game);
        for (int i = 1; i < tick; ++i)
        {
            game.Step(0);
            session.Collect();
        }
        game.Step(transition ? 1 : 0);
        game.End = finish;
        var error = Assert.Throws<GameFailure>(() => session.Collect());
        Assert.Equal(tick, error.Tick);
        Assert.Contains("state", error.Message);
    }

    [Fact]
    public void OnlySceneAndEntryTimeCanDistinguishOtherwiseEqualSnapshots()
    {
        var game = New();
        game.Step(0);
        var node = JsonNode.Parse(game.SaveSnapshot())!;
        var hash = game.StateHash();
        void Apply() => game.RestoreSnapshot(System.Text.Encoding.UTF8.GetBytes(node.ToJsonString()));
        node["scene"] = "one";
        Apply();
        Assert.NotEqual(hash, game.StateHash());
        node["scene"] = "title";
        node["sceneStartTick"] = 1;
        Apply();
        Assert.NotEqual(hash, game.StateHash());
        node["scene"] = "missing";
        Assert.Throws<InvalidDataException>(Apply);
        node.AsObject().Remove("scene");
        Assert.Throws<InvalidDataException>(Apply);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] Cycle(Game game)
    {
        var old = new WeakReference[10_000];
        for (int i = 0; i < old.Length; i++)
        {
            old[i] = new(game.World);
            game.Step(1);
        }
        return old;
    }

    [Fact]
    public void OldWorldsAreCollectibleAndLargeSceneUsesPreparedData()
    {
        var game = New();
        var old = Cycle(game);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.DoesNotContain(old, w => w.IsAlive);
        Assert.Equal(100_000, game.Total);
        var large = New(entities: 1000);
        long start = Stopwatch.GetTimestamp();
        large.Step(1);
        log.WriteLine($"1000 entities: {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F3} ms");
        Assert.Equal(1000, large.World.Entities.Count);
    }
}
