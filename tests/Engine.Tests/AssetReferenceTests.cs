using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Starter;
using Xunit.Abstractions;

namespace Engine.Tests;

[Collection("Audio memory")]
public sealed class AssetReferenceTests(ITestOutputHelper output) : IDisposable
{
    sealed record Art([property: AssetReference("image")] string? Image = null,
        [property: AssetReference("region")] string? Region = null,
        [property: AssetReference("clip")] string? Clip = null,
        [property: AssetReference("sound")] string? Sound = null,
        [property: AssetReference("music")] string? Music = null);
    sealed record DefaultArt([property: AssetReference("image")] string? Image = "typo");
    sealed record Wrong([property: AssetReference("image")] string[] Names);
    sealed class Styled
    {
        public DefaultArt Style { get; init; } = new();
    }
    sealed record Map([property: AssetReference("clip")] Dictionary<string, string> Names);
    sealed record Unknown([property: AssetReference("video")] string Name);
    sealed record Plain(string? Image = null, string? Region = null, string? Clip = null, string? Sound = null, string? Music = null);
    sealed class Game : Simulation<Input>
    {
        public static void Register(ComponentRegistry registry)
        {
            registry.Register<Art>("test.art");
            registry.Register<Plain>("test.plain");
            registry.Register<Styled>("test.styled");
            registry.RegisterResource<DefaultArt>("test.default");
        }

        public Game(string text) : base(60)
        {
            Register(Components);
            LoadScene(text);
        }
        protected override void Update(Input input) { }
    }

    readonly DirectoryInfo dir = Directory.CreateTempSubdirectory();
    string FileName(string name) => Path.Combine(dir.FullName, name);
    string Write(string name, string content)
    {
        File.WriteAllText(FileName(name), content);
        return FileName(name);
    }
    public void Dispose() => dir.Delete(true);

    GameCli<Game, Input> Make(bool configured = true)
    {
        File.WriteAllBytes(FileName("tile.png"), PngFixture.Image(PngFixture.Header(2), [0,1,2,3,4,5,6,7,8]));
        File.Copy(Path.Combine(AppContext.BaseDirectory, "data", "pickup.wav"), FileName("hit.wav"), true);
        var images = Write("images.json", """
            {"format":1,"images":{"hero":{"file":"tile.png","regions":{"idle":{"x":0,"y":0,"width":1,"height":1}},
             "clips":{"walk":{"fps":2,"loop":true,"frames":["idle"]}}}}}
            """);
        var sounds = Write("sounds.json", """
            {"format":1,"sounds":{"hit":"hit.wav"},"music":{"theme":{"file":"hit.wav"}}}
            """);
        return new()
        {
            DefaultScene = FileName("level.json"), RegisterComponents = Game.Register,
            Load = p => new(File.ReadAllText(p)), LoadSceneText = (text, _) => new(text),
            Inspect = (game, _) => new { game.Tick },
            Images = configured ? new(images) : null,
            Sounds = configured ? new(sounds, ["hit"], _ => (_, _) => { }) : null,
            Play = (_, _) => throw new Exception("Opened window")
        };
    }

    static JsonNode Call(GameCli<Game, Input> cli, int expected, params string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        int code = cli.Run(args, stdout, stderr);
        Assert.True(code == expected, $"Expected {expected}, got {code}. {stderr}");
        var raw = (code == 2 ? stderr : stdout).ToString();
        if (args is ["assets"] or ["validate"]) Assert.True(raw.Length <= 20000);
        return JsonNode.Parse(raw)!;
    }

    static string Scene(string kind, string? name) => GameJson.Write(new
    {
        format = 1, resources = new { }, entities = new[] { new { id = "e",
            components = new Dictionary<string, object> { ["test.art"] = new Dictionary<string, string?> { [kind] = name } } } }
    });

    [Fact]
    public void ImageAndSceneEditsAreAtomicInEitherOrder()
    {
        var source = Make();
        string path = Write("level.json", Scene("clip", "hero/walk"));
        string images = File.ReadAllText(FileName("images.json"));
        using var events = new StringWriter();
        var cli = new GameCli<Game, Input>
        {
            DefaultScene = path, Load = source.Load, LoadSceneText = source.LoadSceneText,
            Inspect = source.Inspect, Images = source.Images, Sounds = source.Sounds,
            Window = new("sdl", (game, _, _) => new TestWindow(game, Exercise))
        };
        var result = new StringWriter();
        int code = cli.Run(["play", "--data", dir.FullName, "--watch", "true"], result, events);
        Assert.True(code == 0, events.ToString());

        void Exercise(TestWindow host, SceneWatch<Game, Input> watch)
        {
            host.Game.Step(new(true));
            watch.Recording.Append(new(true));
            long now = 0;
            void Pump() { watch.Pump(now += 150, (next, _) => host.Game = next); Thread.Sleep(1); }
            void Edit(string file, string content, bool ok, bool replayed)
            {
                var game = host.Game;
                string state = game.StateHash();
                var tape = watch.Recording;
                events.GetStringBuilder().Clear();
                Write(file, content);
                var timer = Stopwatch.StartNew();
                while (events.GetStringBuilder().Length == 0)
                {
                    Assert.True(timer.Elapsed.TotalSeconds < 8, file);
                    Pump();
                }
                for (int i = 0; i < 12; i++) Pump();
                var row = JsonNode.Parse(events.ToString())!;
                Assert.Equal(ok, (bool)row["ok"]!);
                Assert.Equal(replayed, (bool)row["replayed"]!);
                Assert.Contains(file, row["changedFiles"]!.ToString());
                Assert.Equal(1, watch.Recording.Ticks);
                if (!replayed)
                {
                    Assert.Same(game, host.Game);
                    Assert.Same(tape, watch.Recording);
                    Assert.Equal(state, host.Game.StateHash());
                }
                else Assert.NotSame(game, host.Game);
            }
            Edit("level.json", Scene("clip", "hero/run"), false, false);
            Edit("images.json", images.Replace("walk", "run"), true, true);
            Edit("images.json", "{", false, false);
            Edit("images.json", images, false, false);
            Assert.NotNull(source.Images!.Load().GetClip("hero/run"));
            Edit("level.json", Scene("clip", "hero/walk"), true, true);
            Edit("images.json", images.Replace("\"fps\":2", "\"fps\":7"), true, false);
            Assert.Equal(7, source.Images!.Load().GetClip("hero/walk").Fps);
        }
    }

    private sealed class TestWindow(Game game, Action<TestWindow, SceneWatch<Game, Input>> run)
        : ISceneWindow<Game, Input>
    {
        private SceneWatch<Game, Input> watch = null!;
        public Game Game { get; set; } = game;
        public string Driver => "test";
        public string Device => "test";
        public bool Vsync => false;
        public void Dispose() { }
        public void Watch(SceneWatch<Game, Input> changes) => watch = changes;
        public void Play(Recording<Input>? tape) => run(this, watch);
    }

    [Fact]
    public void DataAlsoRedirectsSoundProfilesAndManifestQueries()
    {
        var cli = Make();
        Write("level.json", Scene("music", "theme"));
        string data = Directory.CreateDirectory(FileName("source")).FullName;
        foreach (string file in new[] { "tile.png", "hit.wav", "images.json" })
            File.Copy(FileName(file), Path.Combine(data, file));
        Write("source/level.json", Scene("music", "night"));
        Write("source/sounds.json", File.ReadAllText(FileName("sounds.json")).Replace("theme", "night"));
        Call(cli, 0, "validate", "--data", data);
        Call(cli, 0, "sound", "--data", data);
        var result = Call(cli, 0, "assets", "--kind", "music", "--data", data);
        Assert.Equal("night", (string?)Assert.Single(result["assets"]!.AsArray())!["name"]);
        File.Delete(FileName("source/sounds.json"));
        Call(cli, 2, "validate", "--data", data);
        Call(cli, 0, "validate");
    }

    [Theory]
    [InlineData("image", "hero")]
    [InlineData("clip", "hero/walk")]
    [InlineData("region", "hero/idle")]
    [InlineData("sound", "hit")]
    [InlineData("music", "theme")]
    public void AllKindsAreNullableCaseSensitiveAndLocated(string kind, string name)
    {
        var cli = Make();
        Write("level.json", Scene(kind, null));
        Call(cli, 0, "validate");
        Write("level.json", Scene(kind, name));
        Call(cli, 0, "validate");
        var row = Assert.Single(Call(cli, 0, "assets", "--entity", "e")["assets"]!.AsArray())!;
        Assert.Equal(kind, (string?)row["kind"]);
        Assert.Equal(name, (string?)row["name"]);
        Assert.Equal(1, (int)row["useCount"]!);
        foreach (string invalid in new[] { "", "absent", name.ToUpperInvariant() })
        {
            Write("level.json", Scene(kind, invalid));
            var error = Assert.Single(Call(cli, 2, "validate")["errors"]!.AsArray())!;
            Assert.Equal("$.entities[0].components['test.art']." + kind, (string?)error["path"]);
            Assert.Equal("e", (string?)error["entity"]);
            Assert.Equal("test.art", (string?)error["component"]);
            Assert.Equal(kind, (string?)error["kind"]);
            Assert.Equal(name, (string?)error["allowed"]![0]);
            Assert.Equal(1, (int)error["allowedCount"]!);
        }
        var missing = Call(Make(false), 2, "play");
        Assert.Contains("not configured", (string?)missing["error"]);
    }

    [Fact]
    public void UnsupportedContractsFailAtRegistrationAndDiscoveryNeedsNoFiles()
    {
        Assert.Throws<ArgumentException>(() => new ComponentRegistry().Register<Wrong>("bad.names"));
        Assert.Throws<ArgumentException>(() => new ComponentRegistry().Register<Map>("bad.map"));
        Assert.Throws<ArgumentException>(() => new ComponentRegistry().Register<Unknown>("bad.kind"));
        var cli = Make(false);
        var desc = Call(cli, 0, "describe");
        Assert.Equal("clip", (string?)desc["components"]![0]!["schema"]!["properties"]!["clip"]!["assetReference"]);
        Assert.NotNull(desc["commands"]!["assets"]);
        Assert.NotNull(Call(cli, 0, "--help")["commands"]!["assets"]);
    }

    [Fact]
    public void PrefabReportsOnceButKeepsEachUseAndOriginalPath()
    {
        var cli = Make();
        string scene = """{"format":1,"resources":{},"prefabs":{"boss":{"components":{"test.art":{"image":"x"}}}},"entities":["""
            + string.Join(',', Enumerable.Range(0, 1000).Select(i => $"{{\"id\":\"e{i}\",\"prefab\":\"boss\"}}")) + "]}";
        Write("level.json", scene);
        var error = Assert.Single(Call(cli, 2, "validate")["errors"]!.AsArray())!;
        Assert.Equal("$.prefabs['boss'].components['test.art'].image", (string?)error["path"]);
        Assert.Equal("boss", (string?)error["prefab"]);
        Write("level.json", scene.Replace("\"x\"", "\"hero\""));
        var page = Call(cli, 0, "assets", "--name", "hero");
        Assert.Equal(1000, (int)page["assets"]![0]!["useCount"]!);
        Assert.Equal(100, page["uses"]!.AsArray().Count);
        Assert.Equal("boss", (string?)page["uses"]![0]!["prefab"]);
        Assert.Equal((string?)error["path"], (string?)page["uses"]![0]!["path"]);
        var next = Call(cli, 0, ["assets", .. ((string)page["next"]!).Split(' ')]);
        Assert.Equal("e100", (string?)next["uses"]![0]!["entity"]);
        Assert.Single(Call(cli, 0, "assets", "--entity", "e900")["assets"]!.AsArray());
    }

    [Fact]
    public void ErrorsCombineAcrossUnreachableScenesButReplayDoesNotLoadAssets()
    {
        var cli = Make();
        Write("level.json", """{"format":1,"start":"a","scenes":{"a":"a.json","b":"b.json"}}""");
        Write("a.json", Scene("image", null));
        Write("b.json", Scene("clip", "gone"));
        foreach (string command in new[] { "validate", "play" })
            Assert.Equal("b", (string?)Call(cli, 2, command)["errors"]![0]!["scene"]);
        var alternate = Call(cli, 1, "assets", "--kind", "scene", "--start-scene", "b")["assets"]!.AsArray();
        Assert.Equal(0, (int)alternate[0]!["useCount"]!);
        Assert.Equal(1, (int)alternate[1]!["useCount"]!);
        var cold = Make();
        File.Delete(FileName("tile.png"));
        Call(cold, 0, "run", "--ticks", "2");
        Call(cold, 0, "verify", "--checks", Write("check.json", """[{"tick":2,"expect":{"tick":2}}]"""));
        Write("b.json", """{"format":1,"resources":{"test.default":{}},"entities":[],"typo":4}""");
        var both = Call(cli, 2, "validate");
        Assert.Equal(2, (int)both["errorCount"]!);
        Assert.Contains(both["errors"]!.AsArray(), e => (string?)e!["path"] == "$.resources['test.default'].image");
        File.Delete(FileName("b.json"));
        var result = Call(cli, 1, "assets", "--kind", "scene");
        Assert.Equal(2, result["assets"]!.AsArray().Count);
        Assert.NotNull(result["assets"]![1]!["error"]);
    }

    [Fact]
    public void NestedDefaultsAndExplicitOverridesUseTheirOwnSource()
    {
        var cli = Make();
        Write("level.json", """
            {"format":1,"resources":{},"prefabs":{"p":{"components":{"test.styled":{}}}},
             "entities":[{"id":"a","prefab":"p"},{"id":"b","prefab":"p","components":{
                "test.styled":{"style":{"image":"hero"}}}}]}
            """);
        var error = Assert.Single(Call(cli, 2, "validate")["errors"]!.AsArray())!;
        Assert.Equal("$.prefabs['p'].components['test.styled'].style.image", (string?)error["path"]);
        var use = Assert.Single(Call(cli, 1, "assets", "--name", "hero")["uses"]!.AsArray())!;
        Assert.Equal("b", (string?)use["entity"]);
        Assert.Null(use["prefab"]);
        Assert.Equal("$.entities[1].components['test.styled'].style.image", (string?)use["path"]);
    }

    [Fact]
    public void MissingReferencesHaveIndependentErrorAndSuggestionLimits()
    {
        var cli = Make();
        var images = Enumerable.Range(0, 27).Reverse().ToDictionary(i => $"tile{i:D2}", i => new { file = "tile.png" });
        Write("images.json", GameJson.Write(new { format = 1, images }));
        var entities = Enumerable.Range(0, 34).Select(i => new { id = $"e{i}", components =
            new Dictionary<string, object> { ["test.art"] = new { image = "Tile25" } } });
        Write("level.json", GameJson.Write(new { format = 1, resources = new { }, entities }));
        var result = Call(cli, 2, "validate");
        Assert.Equal(34, (int)result["errorCount"]!);
        Assert.Equal(20, result["errors"]!.AsArray().Count);
        var first = result["errors"]![0]!;
        Assert.Equal(27, (int)first["allowedCount"]!);
        Assert.Equal(20, first["allowed"]!.AsArray().Count);
        Assert.Equal("tile25", (string?)first["allowed"]![0]);
        Assert.Equal("level", (string?)first["scene"]);
        var missing = Call(cli, 1, "assets", "--name", "Tile25");
        Assert.Equal(34, (int)missing["total"]!);
        Assert.NotNull(missing["assets"]![0]!["error"]);
    }

    [Fact]
    public void ReportsSoundFailuresAndRawBytesIndependentlyOfTheImageManifest()
    {
        var cli = Make();
        Write("level.json", Scene("music", "theme"));
        Write("broken.wav", "bad");
        Write("sounds.json", """
            {"format":1,"sounds":{"hit":"broken.wav"},"music":{"theme":{"file":"hit.wav"},"intro":{"file":"lost.ogg"}}}
            """);
        var music = Call(cli, 1, "assets", "--kind", "music")["assets"]!.AsArray();
        Assert.Equal(2, music.Count);
        Assert.NotNull(music[0]!["error"]);
        Assert.Null(music[0]!["bytes"]);
        Assert.Equal("theme", (string?)music[1]!["name"]);
        Assert.Equal(1, (int)music[1]!["useCount"]!);
        Assert.Null(music[1]!["error"]);
        var effect = Assert.Single(Call(cli, 1, "assets", "--kind", "sound")["assets"]!.AsArray())!;
        Assert.Equal(3, (int)effect["bytes"]!);
        Assert.NotNull(effect["error"]);
        File.Delete(FileName("sounds.json"));
        Call(cli, 2, "assets");
    }

    [Fact]
    public void LargeSceneQueriesStayBounded()
    {
        var cli = Make();
        foreach (string component in new[] { "test.plain", "test.art" })
        {
            string text = GameJson.Write(new { format = 1, resources = new { },
                entities = Enumerable.Range(0, 10000).Select(i => new { id = $"e{i}",
                    components = new Dictionary<string, object> { [component] = new { image = "hero" } } }) });
            Write("level.json", text);
            foreach (string command in new[] { "validate", "assets" })
            {
                var result = Call(cli, 0, command); // warm the serializer and lazy profiles
                var elapsed = new double[3];
                for (int i = 0; i < elapsed.Length; i++)
                {
                    long time = Stopwatch.GetTimestamp();
                    result = Call(cli, 0, command);
                    elapsed[i] = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                }
                Array.Sort(elapsed);
                output.WriteLine($"10000 {component} {command} median of 3: {elapsed[1]:F2} ms, {result.ToJsonString().Length} chars");
                if (command == "assets")
                    Assert.Equal(component == "test.art" ? 10000 : 0,
                        (int)result["assets"]!.AsArray().Single(x => (string?)x!["name"] == "hero")!["useCount"]!);
            }
        }
    }
}
