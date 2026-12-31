using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;

namespace Engine.Tests;

// Keep the eight-worker filesystem stress out of other collections' allocation measurements.
[CollectionDefinition("CLI verification", DisableParallelization = true)]
public sealed class CliVerificationCollection;

[Collection("CLI verification")]
public sealed class CliWorkflowTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory().FullName;
    int loads, draws, writes;
    string Cases => Path.Combine(root, "cases.json");
    string Images => Path.Combine(root, "images");
    public void Dispose() => Directory.Delete(root, true);

    sealed class Counter() : Simulation<int>(60)
    {
        public override bool Finished => false;
        protected override void Update(int input) { }
    }

    GameCli<Counter, int> Cli(bool missing = false, bool mutate = false, bool fail = false) => new()
    {
        DefaultScene = "counter",
        Load = _ => { Interlocked.Increment(ref loads); return new Counter(); },
        Inspect = (g, _) => new { g.Tick },
        DrawFrame = (g, frame) =>
        {
            Interlocked.Increment(ref draws);
            frame.Begin(32, 16);
            if (mutate) g.Step(1);
        },
        Render = missing ? new RenderCommand("Vulkan unavailable") : new RenderCommand(typeof(string),
            (game, _, _, _, stream) =>
            {
                Interlocked.Increment(ref writes);
                stream.WriteByte((byte)((Counter)game).Tick);
                if (fail) throw new InvalidDataException("Vulkan unavailable");
                return new("test", "test");
            })
    };

    static string Run(GameCli<Counter, int> cli, int expected, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = cli.Run(args, output, error);
        Assert.True(expected == code, $"{code}: {output}{error}");
        Assert.True(output.ToString().Length == 0 ^ error.ToString().Length == 0);
        return output.ToString() + error;
    }

    static JsonObject Read(GameCli<Counter, int> cli, int expected, params string[] args) =>
        JsonNode.Parse(Run(cli, expected, args))!.AsObject();

    const string Two = """
        [{"name":"one","inputs":[{"ticks":2,"input":1}],"observe":[2]},
         {"name":"two","inputs":[{"ticks":3,"input":2}],"checks":[{"tick":3,"expect":{"tick":9}}]}]
        """;

    [Fact]
    public void VerifyDrawsTheFinalStateOnceIncludingMismatches()
    {
        File.WriteAllText(Cases, Two);
        var cli = Cli();
        var result = Read(cli, 1, "verify", "--cases", Cases, "--render", Images);
        Assert.Equal(1, (int)result["failed"]!);
        Assert.Equal((2, 2, 2), (loads, draws, writes));
        int tick = 2;
        foreach (var row in result["results"]!.AsArray())
        {
            var path = Path.Combine(Images, "1", (string)row!["name"]! + ".png");
            Assert.Equal(path, (string)row["image"]!);
            Assert.Equal(new byte[] { (byte)tick++ }, File.ReadAllBytes(path));
        }
        Read(cli, 0, "verify", "--cases", Cases, "--case", "one", "--render", Images);
        Assert.True(File.Exists(Path.Combine(Images, "2", "one.png")));
        Assert.False(File.Exists(Path.Combine(Images, "2", "two.png")));
        Assert.Equal((3, 3, 3), (loads, draws, writes));
    }

    [Fact]
    public void BatchWithoutRenderKeepsTheExistingWireFormat()
    {
        File.WriteAllText(Cases, Two);
        Assert.Equal("""
            {"results":[{"ok":true,"tick":2,"checks":0,"finished":false,"name":"one","observations":[{"tick":2,"state":{"tick":2}}]}],"failed":0,"ok":true,"count":1}
            """ + Environment.NewLine, Run(Cli(), 0, "verify", "--cases", Cases, "--case", "one"));
        Assert.Equal((1, 0, 0), (loads, draws, writes));
    }

    [Fact]
    public void SingleVerificationPreservesOldBytesAndRendersOnRequest()
    {
        File.WriteAllText(Cases, """[{"tick":3,"expect":{"tick":3}}]""");
        var cli = Cli();
        Assert.Equal("""{"ok":true,"tick":3,"checks":1,"finished":false}""" + Environment.NewLine,
            Run(cli, 0, "verify", "--checks", Cases));
        Assert.Equal(0, draws);
        var result = Read(cli, 0, "verify", "--checks", Cases, "--render", Images);
        Assert.Equal(Path.Combine(Images, "1", "verify.png"), (string)result["image"]!);
        Assert.Equal((2, 1, 1), (loads, draws, writes));
        var failure = Read(Cli(missing: true), 2, "verify", "--checks", Cases, "--render", root);
        Assert.False((bool)failure["ok"]!);
        Assert.Equal(3, (int)failure["tick"]!);
        Assert.Contains("Vulkan", (string)failure["imageError"]!);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ImageFailurePreservesAllVerificationResults(bool missing)
    {
        File.WriteAllText(Cases, Two);
        var result = Read(Cli(missing, fail: true), 2, "verify", "--cases", Cases, "--render", Images);
        Assert.False((bool)result["ok"]!);
        Assert.Equal(1, (int)result["failed"]!);
        Assert.Equal(2, loads);
        Assert.Equal(missing ? 0 : 1, writes);
        Assert.Contains("Vulkan", (string)result["imageError"]!);
        Assert.True((bool)result["results"]![0]!["ok"]!);
        Assert.False((bool)result["results"]![1]!["ok"]!);
        Assert.DoesNotContain("imageError", result["results"]!.ToJsonString());
        Assert.False(Directory.Exists(Images));
        Directory.CreateDirectory(Images);
        Read(Cli(missing: true), 2, "verify", "--cases", Cases, "--render", Images);
        Assert.Empty(Directory.GetFileSystemEntries(Images));
    }

    [Fact]
    public void MutationDuringVerificationRenderingFails()
    {
        File.WriteAllText(Cases, Two);
        var result = Read(Cli(mutate: true), 3, "verify", "--cases", Cases, "--render", Images);
        Assert.Contains("changed", result.ToJsonString());
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("CON")]
    [InlineData("ONE")]
    [InlineData("one")]
    public void CheckAllTargetsBeforeLoading(string bad)
    {
        Directory.CreateDirectory(Images);
        File.WriteAllText(Path.Combine(Images, "two.png"), "original");
        File.WriteAllText(Cases, Two.Replace("\"two\"", GameJson.Write(bad)));
        string message = (string)Read(Cli(), 2, "verify", "--cases", Cases, "--render", Images)["error"]!;
        Assert.DoesNotContain("Invalid option", message);
        Assert.True(message.Contains("--render") || message.Contains("Duplicate case name"));
        Assert.Equal(0, loads);
        Assert.Equal("original", File.ReadAllText(Path.Combine(Images, "two.png")));
        Assert.Single(Directory.EnumerateFiles(Images));
    }

    [Fact]
    public void ApiIsPagedStableAndDoesNotLoadAScene()
    {
        var cli = Cli();
        foreach (string[] args in new string[][] { ["api"], ["api", "Frame2D"], ["api", "--find", "a"] })
        {
            var page = Run(cli, 0, args);
            Assert.True(page.Length <= 4000);
            Assert.Equal(page, Run(cli, 0, args));
            if (args.Length == 1 || args.Contains("--find"))
                Assert.True((int)JsonNode.Parse(page)!["remaining"]! > 0);
        }
        var page1 = Read(cli, 0, "api", "--limit", "2");
        var page2 = Read(cli, 0, "api", "--from", "1", "--limit", "1");
        Assert.Equal(2, page1["items"]!.AsArray().Count);
        Assert.Equal((string)page1["items"]![1]!, (string)page2["items"]![0]!);
        Assert.Contains("Frame2D.Rectangle", Run(cli, 0, "api", "--find", "rEcTaNgLe"));
        var typo = Read(cli, 2, "api", "Frme2D");
        Assert.InRange(typo["suggestions"]!.AsArray().Count, 1, 5);
        Assert.Contains("Frame2D", typo["suggestions"]!.ToJsonString());
        var ambiguous = Read(cli, 2, "api", "ComponentAction");
        Assert.Equal(2, ambiguous["candidates"]!.AsArray().Count);
        foreach (var candidate in ambiguous["candidates"]!.AsArray())
            Read(cli, 0, "api", (string)candidate!);
        Read(cli, 2, "api", "--from", "-1");
        Read(cli, 2, "api", "--limit", "0");
        Read(cli, 2, "api", "World", "--find", "Foo");
        Assert.Equal(0, loads);
    }

    [Fact]
    public void RepeatAndConcurrentVerificationReserveDifferentFolders()
    {
        File.WriteAllText(Cases, Two);
        string Verify()
        {
            var suite = Read(Cli(), 0, "verify", "--cases", Cases, "--case", "one", "--render", Images);
            return (string)suite["results"]![0]!["image"]!;
        }
        string first = Verify();
        Assert.Equal(Path.Combine(Images, "1", "one.png"), first);
        File.WriteAllText(first, "keep");
        Assert.Equal(Path.Combine(Images, "2", "one.png"), Verify());
        File.WriteAllText(Path.Combine(Images, "3"), "reserved");
        var paths = new string[8];
        Parallel.For(0, paths.Length, i => paths[i] = Verify());
        Assert.Equal(paths.Length, paths.Distinct().Count());
        Assert.All(paths, p => Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(p)));
        Assert.Equal("keep", File.ReadAllText(first));
        Assert.Equal("reserved", File.ReadAllText(Path.Combine(Images, "3")));
        Assert.Equal(11, Directory.GetFileSystemEntries(Images).Length);
    }

    // Use dedicated workers so a one-core test runner still overlaps reservations.
    static async Task Together(Action<int> call)
    {
        const int count = 8;
        using var start = new Barrier(count);
        await Task.WhenAll(Enumerable.Range(0, count).Select(i => Task.Factory.StartNew(() =>
        {
            start.SignalAndWait();
            call(i);
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ConcurrentEmptyReservationsCanDisappearBeforeTheNextOpen(bool existingRoot)
    {
        if (existingRoot) Directory.CreateDirectory(Images);
        await Together(_ =>
        {
            for (int i = 0; i < 120; i++)
            {
                using var reservation = new VerificationImages(Images, ["one"]);
            }
        });
        if (existingRoot) Assert.True(Directory.Exists(Images));
        if (Directory.Exists(Images)) Assert.Empty(Directory.EnumerateFileSystemEntries(Images));
    }

    [Fact]
    public async Task ConcurrentVerificationKeepsImagesAndFailedDrawResults()
    {
        File.WriteAllText(Cases, Two);
        var saved = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Together(worker =>
        {
            for (int i = 0; i < 12; i++)
            {
                bool missing = (worker + i) % 2 == 0;
                var result = Read(Cli(missing), missing ? 2 : 0,
                    "verify", "--cases", Cases, "--case", "one", "--render", Images);
                Assert.True(result.ContainsKey("results"), result.ToString());
                Assert.Equal(!missing, (bool)result["ok"]!);
                Assert.Equal(0, (int)result["failed"]!);
                var row = Assert.Single(result["results"]!.AsArray())!;
                Assert.True((bool)row["ok"]!);
                Assert.Equal(2, (int)row["observations"]![0]!["state"]!["tick"]!);
                if (missing)
                {
                    Assert.Contains("Vulkan", (string)result["imageError"]!);
                    Assert.False(row.AsObject().ContainsKey("image"));
                }
                else
                {
                    Assert.False(result.ContainsKey("imageError"));
                    saved.Add((string)row["image"]!);
                }
            }
        });
        Assert.Equal(48, saved.Distinct().Count());
        Assert.Equal(saved.Count, Directory.GetFileSystemEntries(Images).Length);
        Assert.All(saved, path => Assert.Equal(new byte[] { 2 }, File.ReadAllBytes(path)));
    }

    [Fact]
    public void ReservationPropagatesAnInvalidRoot()
    {
        File.WriteAllText(Images, "preserve");
        Assert.ThrowsAny<IOException>(() => new VerificationImages(Images, ["one"]));
        Assert.Equal("preserve", File.ReadAllText(Images));
    }

    [Fact]
    public void ApiPagesByCharactersAndSortsByMemberName()
    {
        var cli = Cli();
        var frame = Read(cli, 0, "api", "Frame2D");
        Assert.Equal(0, (int)frame["remaining"]!);
        var actual = frame["items"]!.AsArray().Select(x => (string)x!).ToList();
        Assert.StartsWith("Frame2D(", actual[0]);
        int index = -1;
        foreach (string member in new[] { "Begin(", "Rectangle(", "Sprite(", "Text(" })
        {
            int next = actual.FindIndex(s => s.Contains(member));
            Assert.True(next > index, member);
            index = next;
        }
        Assert.True(Read(cli, 0, "api")["items"]!.AsArray().Count > 20);
        var game = Run(cli, 0, "api", "GameCli");
        Assert.Contains("GameCli<TGame, TInput>", game);
        Assert.DoesNotContain(@"\u003C", game);
        Assert.DoesNotContain(@"\u003E", game);
        foreach (var property in new[] { "Load", "Inspect", "DefaultScene" })
            Assert.Contains(JsonNode.Parse(game)!["items"]!.AsArray(), item =>
                ((string)item!).Contains("required ") && ((string)item!).Contains(" " + property + " {"));
    }

    [Fact]
    public void ApiIncludesDerivationHooksAndExtensionsButOmitsRecordBoilerplate()
    {
        var cli = Cli();
        var derived = Read(cli, 0, "api", "SystemSimulation");
        Assert.Equal("public abstract class SystemSimulation<TInput> : Simulation<TInput>", (string)derived["declaration"]!);
        Assert.Contains("protected void AddSystem(Action<TInput> system)", derived["items"]!.AsArray().Select(x => (string)x!));
        var parent = Run(cli, 0, "api", (string)derived["baseType"]!);
        Assert.Contains("protected abstract void Update(TInput input)", parent);
        Assert.Contains("protected virtual void OnRestored()", parent);
        var timer = Run(cli, 0, "api", "TickTimer");
        Assert.Contains("Start(this ref TickTimer timer,", timer);
        Assert.Contains("Restart(this ref TickTimer timer,", timer);
        var record = Run(cli, 0, "api", "DrawCommand");
        Assert.Contains("Bounds(this DrawCommand", record);
        foreach (string name in new[] { "Equals(", "GetHashCode(", "ToString(", "Deconstruct(" })
            Assert.DoesNotContain(name, record);
    }

    [Fact]
    public void ApiShowsUsableSignatures()
    {
        string Show(string name) => string.Join("\n", Read(Cli(), 0, "api", name, "--limit", "500")
            ["items"]!.AsArray().Select(x => (string)x!));
        Assert.Contains("float stroke = 0", Show("Frame2D"));
        Assert.Contains("string? signal = null", Show("StateRules"));
        Assert.Contains("ref StateValue state", Show("StateRules"));
        Assert.Contains("in ParticleEmitter emitter", Show("ParticleEffect"));
        Assert.Contains("Span<Particle> output", Show("ParticleEffect"));
        Assert.Contains("Direction(", Show("ControlState"));
        Assert.Contains("Elapsed", Show("TransitionReason"));
        Assert.Contains("string? Previous", Show("StateValue"));
        Assert.Contains("GetResource<T>", Show("World"));
        Assert.Contains("T? FromElement<T>(JsonElement value)", Show("GameJson"));
        Assert.Contains("Text(", Show("Frame2D"));
        Assert.Equal(3, Show("Frame2D").Split("LinearGradient(").Length - 1);
        Assert.Contains("Vector2? center = null", Show("ParticleEffect"));
        Assert.Contains("SaveSlot<T>(string path, int version)", Show("SaveSlot"));
        Assert.Equal(0, loads);
    }

    [Fact]
    public void EnablingSuggestedHooksMakesDisabledCommandsUsable()
    {
        File.WriteAllText(Cases, """{"format":1,"root":{"kind":"text","name":"title","fontSize":16}}""");
        var cli = new GameCli<Counter, int>
        {
            DefaultScene = "counter",
            Load = _ =>
            {
                var game = new Counter();
                CollisionSpace2D.Register(game.Components);
                CollisionSpace2D.Create(game.World, new CollisionLayer2D("unit", [], []));
                game.World.Spawn("actor").Add(new CollisionBody2D(new(5, 5), "unit", radius: 1));
                return game;
            },
            Inspect = (g, _) => new { g.Tick },
            RegisterComponents = CollisionSpace2D.Register,
            Collision = CollisionQuery2D.Read<int>,
            Pathfinding = (g, o) => PathQuery2D.Read(g, o, new Pathfinder2D(3, 3, 10)),
            Ui = new(Cases, new(80, 40), (_, ui) => ui.Set("title", "Ready"), (_, input) => input)
        };
        foreach (string name in new[] { "trace", "collision", "path", "ui" })
        {
            Assert.Null(Read(cli, 0, "--help")["disabled"]![name]);
            Assert.Equal(name, (string)Read(cli, 0, "describe", "--command", name)["command"]!);
        }
        Read(cli, 0, "trace", "--to", "1", "--out", Path.Combine(root, "test.jsonl"));
        Read(cli, 0, "collision", "--entity", "actor");
        Read(cli, 0, "path", "--entity", "actor", "--goal", "15,5");
        Read(cli, 0, "ui");
    }

    [Fact]
    public void DisabledCommandsOfferNextStepsAndDescribeIsFocused()
    {
        var cli = Cli();
        var disabled = Read(cli, 0, "--help")["disabled"]!.AsObject();
        foreach (var (command, why) in disabled)
        {
            string message = (string)Read(cli, 2, command)["error"]!;
            Assert.Contains((string)why!, message);
            Assert.DoesNotContain("Unknown command", message);
        }
        Assert.Contains("observe", (string)disabled["trace"]!);
        Assert.Contains("RegisterComponents", (string)disabled["trace"]!);
        Assert.Contains("Collision", (string)disabled["collision"]!);
        Assert.Contains("Pathfinding", (string)disabled["path"]!);
        Assert.Contains("Ui", (string)disabled["ui"]!);
        var result = Read(cli, 0, "describe", "--command", "verify");
        Assert.Contains("--render", result["options"]!.ToJsonString());
        Assert.DoesNotContain("components", result.ToJsonString());
        Assert.Contains("--checks", (string)Read(cli, 2, "verify", "--ticks", "3")["error"]!);
        Assert.Equal(0, loads);
    }
}
