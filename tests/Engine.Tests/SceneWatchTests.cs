using System.Diagnostics;
using System.Text.Json.Nodes;
using Engine.Cli;
using Engine.Core;
using Relay;
using Skyway;
using Starter;
using Sunpost;
using Xunit.Abstractions;

namespace Engine.Tests;

public class SceneWatchTests(ITestOutputHelper log) : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    private string FileName => Path.Combine(root.FullName, "scene.json");
    private static string Source(string folder = "starter") =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, folder, "level.json"));
    private static string Scene(int goal) => Source().Replace("\"goal\": 120", $"\"goal\": {goal}");
    public void Dispose() => root.Delete(true);

    [Theory]
    [InlineData("--help")]
    [InlineData("describe")]
    public void AdvertiseWatchOnlyForAnSdlSceneLoader(string command)
    {
        JsonNode Describe(bool loader, string window)
        {
            var cli = new GameCli<Demo, Input>
            {
                DefaultScene = FileName, Load = _ => new(Source()),
                LoadSceneText = loader ? (text, _) => new(text) : null,
                Window = new(window, (_, _, _) => throw new Exception("Opened window")),
                Inspect = (g, id) => g.Snapshot(id)
            };
            var output = new StringWriter();
            Assert.Equal(0, cli.Run([command], output, TextWriter.Null));
            return JsonNode.Parse(output.ToString())!;
        }
        var enabled = Describe(true, "sdl");
        var disabled = Describe(false, "sdl");
        foreach (var (name, options) in enabled["commands"]!.AsObject())
        {
            var args = options!.AsArray();
            if (!args.Any(arg => (string?)arg == "--scene")) continue;
            Assert.Equal("--start-scene", (string?)args.Last());
            Assert.DoesNotContain("--start-scene", disabled["commands"]![name]!.ToJsonString());
            args.RemoveAt(args.Count - 1);
        }
        if (command == "describe")
        {
            Assert.NotNull(enabled["sceneList"]!["properties"]!["scenes"]);
            enabled.AsObject().Remove("sceneList");
        }
        var flags = enabled["commands"]!["play"]!.AsArray();
        Assert.Equal("--watch", (string?)flags.Last());
        flags.RemoveAt(flags.Count - 1);
        Assert.True(JsonNode.DeepEquals(enabled, disabled));
        Assert.DoesNotContain("--watch", Describe(true, "other").ToJsonString());
    }

    [Fact]
    public void LiveReplacementReevaluatesTheMusicWithoutAnEntryEvent()
    {
        File.WriteAllText(FileName, Scene(120));
        var watch = new SceneWatch<Demo, Input>(FileName, 0, (text, _) => new(text), TextWriter.Null, out var game);
        var profile = new SoundProfile<Demo, Input>("unused", ["door"], _ => (_, _) => { })
        {
            Music = g => g.Goal == 120 ? "slow" : "quick",
            OnEnter = (_, _, _) => throw new Exception("Unexpected entry")
        };
        var session = profile.Start(game);
        Assert.Equal("slow", session.Music);
        game.Step(new(true));
        watch.Recording.Append(new(true));
        Assert.Empty(session.Collect());
        File.WriteAllText(FileName, Scene(240));
        Until(watch, (next, _) => session = profile.Start(next), () => session.Music == "quick");
        Assert.Equal("quick", session.Music);
        Assert.Empty(session.Collect());
    }

    [Fact]
    public void ReturningToTheActiveSceneAcknowledgesRecoveryWithoutReplacingAnything()
    {
        File.WriteAllText(FileName, Scene(120));
        var output = new StringWriter();
        int loads = 0, swaps = 0;
        var watch = new SceneWatch<Demo, Input>(FileName, 0, (text, _) =>
        {
            loads++;
            return new(text);
        }, output, out var game);
        void Replace(Demo next, Recording<Input> _) { swaps++; game = next; }
        JsonNode Edit(string text)
        {
            output.GetStringBuilder().Clear();
            File.WriteAllText(FileName, text);
            Until(watch, Replace, () => output.GetStringBuilder().Length != 0);
            Assert.True(output.GetStringBuilder().Length > 0, "Missing scene result");
            return JsonNode.Parse(output.ToString())!;
        }
        Assert.True((bool)Edit(Scene(240))["ok"]!);
        var original = game;
        var tape = watch.Recording;
        Assert.False((bool)Edit("{")["ok"]!);
        game.Step(new(true));
        tape.Append(new(true));
        string hash = game.StateHash();
        var restored = Edit(Scene(240));
        Assert.True((bool)restored["ok"]!);
        Assert.Equal(hash, (string?)restored["hash"]);
        Assert.Equal(1, (int)restored["tick"]!);
        Assert.Equal(watch.Metadata.SceneHash, (string?)restored["sceneHash"]);
        File.WriteAllText(FileName, Scene(240) + "\n");
        for (int i = 0; i < 20; i++) { watch.Pump(now += 150, Replace); Thread.Sleep(2); }
        Assert.Single(output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Same(original, game);
        Assert.Equal(hash, game.StateHash());
        Assert.Same(tape, watch.Recording);
        Assert.Equal(1, tape.Ticks);
        Assert.Equal(3, loads);
        Assert.Equal(1, swaps);
    }

    [Theory]
    [InlineData("play --renderer sdl --watch true", "play --renderer sdl --scene")]
    [InlineData("play --scene FILE --watch true", "LoadSceneText")]
    [InlineData("play --renderer winforms --scene FILE --watch true", "--renderer sdl")]
    [InlineData("play --renderer sdl --scene FILE --watch on", "true or false")]
    [InlineData("play --renderer sdl --scene FILE --watch true", "LoadSceneText")]
    public void WatchErrorsPrecedeOpeningTheWindow(string args, string expected)
    {
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = FileName,
            Load = _ => new Demo(Source()),
            Inspect = (g, id) => g.Snapshot(id),
            Play = (_, _) => throw new Exception("Unexpected desktop window"),
            Window = new("sdl", (_, _, _) => throw new Exception("Unexpected SDL window"))
        };
        var error = new StringWriter();
        Assert.Equal(2, cli.Run(args.Split(' '), TextWriter.Null, error));
        Assert.Contains(expected, JsonNode.Parse(error.ToString())!["error"]!.GetValue<string>());
        log.WriteLine(error.ToString());
    }

    // Supply a monotonic polling clock, independently of the game's fixed update rate.
    private long now;
    private void Until<T, I>(SceneWatch<T, I> watch, Action<T, Recording<I>> install, Func<bool> done)
        where T : Simulation<I> where I : struct
    {
        var timeout = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "No watch result");
            watch.Pump(now += 150, install);
            Thread.Sleep(1);
        }
    }

    [Theory]
    [InlineData("starter")]
    [InlineData("data")]
    [InlineData("sunpost")]
    [InlineData("skyway")]
    public void EverySubsequentTickMatchesFreshReplay(string name)
    {
        switch (name)
        {
            case "starter": Compare<Demo, Input>(s => new(s), Scene(108)); break;
            case "data": Compare<RelayGame, Move>(s => new(s), Source(name).Replace("\"timeLimitSeconds\": 30", "\"timeLimitSeconds\": 32")); break;
            case "sunpost": Compare<CourierGame, Control>(s => new(s), Source(name).Replace("\"timeLimit\": 45", "\"timeLimit\": 47")); break;
            case "skyway": Compare<SkyGame, Drive>(s => new(s), Source(name).Replace("-29 ", "-28.9 ")); break;
        }

        void Compare<T, I>(Func<string, T> load, string changed) where T : Simulation<I> where I : struct
        {
            File.WriteAllText(FileName, Source(name));
            var error = new StringWriter();
            var watch = new SceneWatch<T, I>(FileName, 0, (text, _) => load(text), error, out var game);
            string path = Path.Combine(AppContext.BaseDirectory, name, "win.json");
            var inputs = Replay<I>.Read(path).Inputs
                .SelectMany(s => Enumerable.Repeat(s.Input, s.Ticks)).ToArray();
            var cli = new GameCli<T, I>
            {
                DefaultScene = FileName, Load = file => load(File.ReadAllText(file)),
                Inspect = (g, _) => g.StateHash()
            };
            int mid = inputs.Length / 2;
            foreach (var input in inputs.Take(mid))
            {
                game.Step(input);
                watch.Recording.Append(input);
            }
            string oldHash = game.StateHash();
            File.WriteAllText(FileName, changed);
            Until(watch, (next, _) => game = next, () => error.GetStringBuilder().Length > 0);
            var result = JsonNode.Parse(error.ToString())!;
            Assert.True(result["ok"]!.GetValue<bool>(), error.ToString());
            Assert.Equal(mid, result["tick"]!.GetValue<long>());
            Assert.NotEqual(oldHash, game.StateHash());
            Assert.Equal(game.StateHash(), result["hash"]!.GetValue<string>());
            Assert.Equal(SceneHash.FromFile(FileName), result["sceneHash"]!.GetValue<string>());
            for (int tick = mid; tick <= inputs.Length; tick++)
            {
                var output = new StringWriter();
                Assert.Equal(0, cli.Run(["run", "--replay", path, "--ticks", tick.ToString()], output, TextWriter.Null));
                Assert.Equal(game.StateHash(), JsonNode.Parse(output.ToString())!["state"]!.GetValue<string>());
                if (tick < inputs.Length) game.Step(inputs[tick]);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedShortGameNeverTruncatesTheLiveRecording(bool removeFile)
    {
        File.WriteAllText(FileName, Scene(120));
        var events = new StringWriter();
        void Check(Demo next)
        {
            if (next.Goal != 40) return;
            Assert.Equal(40, next.Tick);
            if (removeFile) File.Delete(FileName);
            else throw new InvalidOperationException("draw failed");
        }
        var watch = new SceneWatch<Demo, Input>(FileName, 0, (json, _) => new(json), events, out var game, Check);
        var original = watch.Recording;
        for (int i = 0; i < 100; i++)
        {
            original.Append(new(true));
            game.Step(new(true));
        }
        var state = game.StateHash();
        string hash = watch.Metadata.SceneHash;
        File.WriteAllText(FileName, Scene(40));
        void Replace(Demo next, Recording<Input> tape) => game = next;
        Until(watch, Replace, () => events.GetStringBuilder().Length > 0);
        var failure = JsonNode.Parse(events.ToString())!;
        Assert.False(failure["ok"]!.GetValue<bool>());
        Assert.Equal(40, failure["tick"]!.GetValue<int>());
        Assert.Contains(removeFile ? "confirm" : "draw failed", failure["error"]!.GetValue<string>());
        Assert.Equal(state, game.StateHash());
        Assert.Same(original, watch.Recording);
        Assert.Equal(100, watch.Recording.Ticks);
        Assert.Equal(100, Assert.Single(original.Segments).Ticks);
        Assert.Equal(hash, watch.Metadata.SceneHash);

        events.GetStringBuilder().Clear();
        File.WriteAllText(FileName, Scene(150));
        Until(watch, Replace, () => events.GetStringBuilder().Length > 0);
        var expected = new Demo(Scene(150));
        for (int i = 0; i < 100; i++) expected.Step(new(true));
        Assert.Equal(expected.StateHash(), game.StateHash());
        Assert.Equal(SceneHash.FromFile(FileName), watch.Metadata.SceneHash);
        Assert.Equal(100, watch.Recording.Ticks);
        string path = Path.Combine(root.FullName, "saved.json");
        using (var file = File.Create(path))
            new Replay<Input>(watch.Recording.Segments.ToArray(), watch.Metadata).Write(file);
        var output = new StringWriter();
        var cli = new GameCli<Demo, Input>
        {
            DefaultScene = FileName, Load = file => new Demo(File.ReadAllText(file)), Inspect = (g, id) => g.Snapshot(id)
        };
        Assert.Equal(0, cli.Run(["run", "--replay", path], output, TextWriter.Null));
        var replay = JsonNode.Parse(output.ToString())!;
        Assert.Equal(game.Tick, replay["tick"]!.GetValue<long>());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(GameJson.Write(game.Snapshot(null))), replay["state"]));
    }

    [Fact]
    public void FinishEarlyContinueAfterFinishAndRestartAtZero()
    {
        File.WriteAllText(FileName, Scene(120));
        var lines = new StringWriter();
        var watch = new SceneWatch<Demo, Input>(FileName, 0, (json, _) => new(json), lines, out var game);
        void Change(int goal, int tick)
        {
            lines.GetStringBuilder().Clear();
            File.WriteAllText(FileName, Scene(goal));
            Until(watch, (g, _) => game = g, () => lines.GetStringBuilder().Length > 0);
            Assert.Equal(tick, game.Tick);
            Assert.Equal(tick, watch.Recording.Ticks);
            Assert.Equal(goal, game.Goal);
            Assert.Equal(game.Finished, JsonNode.Parse(lines.ToString())!["finished"]!.GetValue<bool>());
        }
        Change(200, 0);
        for (int i = 0; i < 100; i++)
        {
            var input = new Input(i != 1);
            game.Step(input);
            watch.Recording.Append(input);
        }
        Change(40, 41);
        Assert.True(game.Finished);
        Assert.Equal(39, watch.Recording.Segments.Last().Ticks);
        Change(90, 41);
        Assert.False(game.Finished);
        game.Step(new(true));
        Assert.Equal(41, game.X);
        game = game.Restart();
        watch.Recording.Clear();
        Assert.Equal(90, game.Goal);
        Change(60, 0);
    }

    private sealed class Faulty : Simulation<Input>
    {
        private readonly bool fail;

        public Faulty(bool fail, long seed) : base(60)
        {
            this.fail = fail;
            RandomStreams.Register(Components);
            World.AddResource(new RandomStreams(seed));
        }

        protected override void Update(Input input)
        {
            World.GetResource<RandomStreams>().GetStream("test").NextUInt32();
            if (fail && Tick == 2) throw new InvalidOperationException("broken replay");
        }
    }

    [Fact]
    public void FailureOnThirdStepDoesNotTouchTheRunningGameOrSeed()
    {
        File.WriteAllText(FileName, "1");
        var errors = new StringWriter();
        List<long> seeds = [];
        var watch = new SceneWatch<Faulty, Input>(FileName, 734,
            (json, seed) => { seeds.Add(seed); return new Faulty(json == "2", seed); }, errors, out var game);
        void Step() { watch.Recording.Append(default); game.Step(default); }
        for (int i = 0; i < 6; i++) Step();
        var hash = game.StateHash();
        void Replace(Faulty next, Recording<Input> _) => game = next;
        File.WriteAllText(FileName, "2");
        Until(watch, Replace, () => errors.GetStringBuilder().Length > 0);
        Assert.Equal(3, JsonNode.Parse(errors.ToString())!["tick"]!.GetValue<int>());
        Assert.Equal(hash, game.StateHash());
        Step();
        errors.GetStringBuilder().Clear();
        File.WriteAllText(FileName, "3");
        Until(watch, Replace, () => errors.GetStringBuilder().Length > 0);
        Assert.True(JsonNode.Parse(errors.ToString())!["ok"]!.GetValue<bool>(), errors.ToString());
        Assert.Equal(7, game.Tick);
        Assert.Equal(new long[] { 734, 734, 734 }, seeds);
        Assert.Equal(734, watch.Metadata.Seed);
        var expected = new Faulty(false, 734);
        for (int i = 0; i < 7; i++) expected.Step(default);
        Assert.Equal(expected.StateHash(), game.StateHash());
    }

    [Fact]
    public void SunpostReplaysLoadedInputsAndRejectsTheOldSaveAfterAnEdit()
    {
        string scene = Source("sunpost");
        File.WriteAllText(FileName, scene);
        var output = new StringWriter();
        var watch = new SceneWatch<CourierGame, Control>(FileName, 0, (json, _) => new(json), output, out var game);
        var slot = new Recording<Control>();
        for (int i = 0; i < 60; ++i)
        {
            var input = new Control(1, i == 40);
            game.Step(input);
            slot.Append(input);
        }
        var save = game.Save(slot);
        game = CourierGame.Resume(scene, save, out var restored);
        foreach (var segment in restored.Segments)
            for (int i = 0; i < segment.Ticks; i++) watch.Recording.Append(segment.Input);
        var edited = scene.Replace("\"timeLimit\": 45", "\"timeLimit\": 42");
        File.WriteAllText(FileName, edited);
        Until(watch, (next, _) => game = next, () => output.GetStringBuilder().Length > 0);
        var expected = new CourierGame(edited);
        for (int i = 0; i < 60; ++i) expected.Step(new Control(1, i == 40));
        Assert.Equal(expected.StateHash(), game.StateHash());
        Assert.Throws<InvalidDataException>(() => CourierGame.Resume(game.SceneJson, save, out _));
        Assert.Equal(game.StateHash(), CourierGame.Resume(edited, game.Save(watch.Recording), out _).StateHash());
    }

    // Yield between polls while the file reader and the game advance independently.
    internal static Task PumpUntilOutput(StringWriter output, Action pump)
    {
        var timeout = Stopwatch.StartNew();
        while (output.GetStringBuilder().Length == 0)
        {
            Assert.True(timeout.Elapsed < TimeSpan.FromSeconds(10), "No watch result");
            pump();
            // File reads run independently. Avoid spending the deadline waiting
            // for a continuation on a busy test worker pool.
            Thread.Sleep(1);
        }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task InvalidScenesReportDetailsOnceAndPlayContinues()
    {
        File.WriteAllText(FileName, Scene(120));
        var errors = new StringWriter();
        var watch = new SceneWatch<Demo, Input>(FileName, 0, (json, _) => new(json), errors, out var game);
        void Replace(Demo next, Recording<Input> _) => game = next;
        foreach (string bad in new[] { "{", Scene(999) })
        {
            var hash = game.StateHash();
            File.WriteAllText(FileName, bad);
            await PumpUntilOutput(errors, () => watch.Pump(now += 150, Replace));
            for (int i = 0; i < 12; i++) { watch.Pump(now += 150, Replace); await Task.Delay(1); }
            var failure = JsonNode.Parse(errors.ToString())!;
            Assert.False(failure["ok"]!.GetValue<bool>());
            Assert.NotEmpty(failure["errors"]!.AsArray());
            Assert.Equal(hash, game.StateHash());
            game.Step(new(true));
            watch.Recording.Append(new(true));
            errors.GetStringBuilder().Clear();
        }
        File.WriteAllText(FileName, Scene(50));
        await PumpUntilOutput(errors, () => watch.Pump(now += 150, Replace));
        Assert.Equal(50, game.Goal);
        Assert.Equal(2, game.X);
    }

    [Fact]
    public void WaitsForStableContentAndDiscardsEditsDuringConstruction()
    {
        File.WriteAllText(FileName, Scene(120));
        var errors = new StringWriter();
        int loads = 0, changes = 0;
        Demo Load(string text, long seed)
        {
            loads++;
            var g = new Demo(text);
            if (g.Goal == 55) File.WriteAllText(FileName, Scene(56));
            return g;
        }
        var watch = new SceneWatch<Demo, Input>(FileName, 0, Load, errors, out var game);
        void Install(Demo next, Recording<Input> _) { game = next; changes++; }
        void Wait()
        {
            for (int i = 0; i < 15; i++) { watch.Pump(now += 150, Install); Thread.Sleep(2); }
        }
        File.SetLastWriteTimeUtc(FileName, DateTime.UtcNow.AddDays(-1));
        Wait();
        File.WriteAllText(FileName, Scene(120));
        Wait();
        File.WriteAllText(FileName, Scene(120) + "\n");
        Wait();
        File.Delete(FileName);
        Wait();
        using (File.Open(FileName, FileMode.Create, FileAccess.Write, FileShare.None)) Wait();
        File.WriteAllText(FileName, "{");
        watch.Pump(now += 150, Install);
        File.WriteAllText(FileName, Scene(55));
        Until(watch, Install, () => changes == 1);
        Assert.Equal(56, game.Goal);
        Assert.Equal(3, loads);
        Assert.Equal(56, new Demo(File.ReadAllText(FileName)).Goal);
        Assert.True(JsonNode.Parse(errors.ToString())!["ok"]!.GetValue<bool>());
        for (int i = 0; i < 10; i++)
        {
            File.WriteAllText(FileName + ".new", Scene(60 + i));
            File.Move(FileName + ".new", FileName, true);
            watch.Pump(++now, Install);
        }
        Until(watch, Install, () => game.Goal == 69);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void LongReplayYieldsToTheHostAndFiftyReplacementsReleaseOldRounds()
    {
        File.WriteAllText(FileName, Scene(120));
        var watch = new SceneWatch<Demo, Input>(FileName, 0, (json, _) => new(json), TextWriter.Null, out var game);
        for (int i = 0; i < 36000; i++)
        {
            Input input = new(i % 1000 == 0);
            game.Step(input);
            watch.Recording.Append(input);
        }
        var old = new List<WeakReference>();
        var timer = Stopwatch.StartNew();
        double longest = 0;
        int calls = 0, count = 0;
        void Install(Demo next, Recording<Input> tape)
        {
            old.Add(new WeakReference(game));
            old.Add(new WeakReference(watch.Recording));
            game = next;
            count++;
        }
        for (int i = 0; i < 50; i++)
        {
            File.WriteAllText(FileName, Scene(150 + i));
            int slices = 0;
            while (count == i)
            {
                long start = Stopwatch.GetTimestamp();
                bool busy = watch.Pump(now += 150, Install);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (i == 0) longest = Math.Max(longest, ms);
                if (!busy) Thread.Sleep(1);
                else if (count == i)
                {
                    // The owner can handle a close here without exposing any partial replay.
                    Assert.Equal(36000, game.Tick);
                    Assert.Equal(36000, watch.Recording.Ticks);
                    slices++;
                }
                Assert.True(timer.Elapsed < TimeSpan.FromSeconds(45));
            }
            if (i == 0)
            {
                calls = slices;
                log.WriteLine($"36000 ticks: {calls} turns, max {longest:F3} ms, elapsed {timer.Elapsed.TotalMilliseconds:F3} ms");
            }
            Assert.True(slices > 1);
            Assert.Equal(36, game.X);
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        int live = old.Count(w => w.IsAlive);
        log.WriteLine($"50 replacements: {live}/{old.Count} prior games and tapes still live");
        Assert.InRange(live, 0, 2);
    }
}
