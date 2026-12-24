using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;

namespace Engine.Cli;

/// <summary>Optional presentation session. Headless commands never create one.</summary>
public interface IGameView<TGame, TInput> : IDisposable where TInput : struct
{
    object Info { get; }
    void Play(TGame game, Recording<TInput>? tape);
    void Capture(TGame game, string path);
}

internal sealed class GameFailure(Exception error, long tick, string phase,
    bool? recordingSaved = null, string? recordingError = null) : Exception(error.Message, error)
{
    public Exception Error => InnerException!;
    public long Tick { get; } = tick;
    public string Phase { get; } = phase;
    public bool? RecordingSaved { get; } = recordingSaved;
    public string? RecordingError { get; } = recordingError;
}

/// <summary>Games supply the scene format, the public state and optional presentation hooks.</summary>
public sealed class GameCli<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    public required string DefaultScene { get; init; }
    public Type? SceneType { get; init; }
    public required Func<string, TGame> Load { get; init; }
    public required Func<TGame, string?, object> Inspect { get; init; }
    /// <summary>Use the game's registration method to discover components without loading a scene.</summary>
    public Action<ComponentRegistry>? RegisterComponents { get; init; }
    public Action<TGame, Recording<TInput>?>? Play { get; init; }
    public Action<TGame, string>? Capture { get; init; }
    public string[] Renderers { get; init; } = [];
    public Func<string, string?, IGameView<TGame, TInput>>? OpenView { get; init; }

    public int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        output ??= Console.Out;
        error ??= Console.Error;
        try
        {
            var result = Execute(args);
            output.WriteLine(GameJson.Write(result));
            return result is Mismatch ? 1 : 0;
        }
        catch (GameFailure failure)
        {
            var ex = failure.Error;
            error.WriteLine(GameJson.Write(new
            {
                ok = false, error = ex.Message, exception = ex.GetType().Name, failure.Tick, failure.Phase,
                ex.StackTrace, failure.RecordingSaved, failure.RecordingError, issueGuide = IssueReport.Support
            }));
            return 3;
        }
        catch (SceneLoadException ex)
        {
            error.WriteLine(GameJson.Write(new
            {
                ok = false, error = ex.Message, ex.Errors, ex.ErrorCount, issueGuide = IssueReport.Support
            }));
            return 2;
        }
        catch (Exception ex) when (IsInputError(ex))
        {
            error.WriteLine(GameJson.Write(new { ok = false, error = ex.Message, issueGuide = IssueReport.Support }));
            return 2;
        }
    }

    private static bool IsInputError(Exception ex) => ex is ArgumentException or IOException or InvalidDataException
        or JsonException or UnauthorizedAccessException or KeyNotFoundException or SceneLoadException;

    private static bool IsGameError(Exception ex) => ex is not (OutOfMemoryException or GameFailure) &&
        (!IsInputError(ex) || Simulation<TInput>.FailedTick(ex) != null);

    private static object PlayRecorded(TGame game, string target, Action<TGame, Recording<TInput>?> play,
        IGameView<TGame, TInput>? view)
    {
        var recording = new Recording<TInput>();
        Exception? failure = null;
        try
        {
            using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            try { play(game, recording); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex; }
            using var writer = new StreamWriter(stream);
            writer.WriteLine(GameJson.Write(recording.Segments));
        }
        catch (Exception writeError) when (failure != null && writeError is not OutOfMemoryException)
        {
            throw new GameFailure(failure, Simulation<TInput>.FailedTick(failure) ?? recording.Ticks,
                "play", false, writeError.Message);
        }
        if (failure != null)
            throw new GameFailure(failure, Simulation<TInput>.FailedTick(failure) ?? recording.Ticks, "play", true);
        string path = Path.GetFullPath(target);
        return view == null ? new { ok = true, recording = path, ticks = recording.Ticks } :
            new { ok = true, recording = path, ticks = recording.Ticks, renderer = view.Info };
    }

    private object Execute(string[] args)
    {
        var commands = new Dictionary<string, string[]>
        {
            ["describe"] = [],
            ["report"] = ["--out", "--scene", "--replay", "--checks", "--entity", "--ticks"],
            ["verify"] = ["--scene", "--replay", "--checks", "--entity"],
            ["validate"] = ["--scene", "--replay"],
            ["run"] = ["--scene", "--replay", "--ticks", "--entity"]
        };
        ComponentRegistry? registry = null;
        if (RegisterComponents != null &&
            args.FirstOrDefault() is null or "help" or "--help" or "describe" or "inspect" or "snapshot")
        {
            registry = new();
            RegisterComponents(registry);
            if (registry.Count > 0)
            {
                commands["inspect"] = ["--scene", "--replay", "--ticks", "--entity", "--component"];
                commands["snapshot"] = ["--scene", "--replay", "--ticks", "--out"];
            }
        }
        if (Play != null) commands["play"] = ["--scene", "--record"];
        if (Capture != null) commands["capture"] = ["--scene", "--replay", "--ticks", "--out"];
        if (OpenView != null)
        {
            commands["play"] = ["--scene", "--record", "--renderer", "--shader"];
            commands["capture"] = ["--scene", "--replay", "--ticks", "--out", "--renderer", "--shader"];
        }
        if (args.Length == 0 || args[0] is "help" or "--help")
            return new { ok = true, commands, support = IssueReport.Support, defaultScene = DefaultScene,
                Renderers, captureRequires = commands.ContainsKey("capture") ? "--out FILE.png" : null };

        string command = args[0];
        if (!commands.TryGetValue(command, out var allowed))
            throw new ArgumentException($"Unknown command '{command}'. Use --help.");
        var options = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; i += 2)
        {
            string key = args[i];
            if (!allowed.Contains(key)) throw new ArgumentException($"Invalid option '{key}' for {command}.");
            if (i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(args[i + 1]))
                throw new ArgumentException($"Missing value for {key}.");
            if (!options.TryAdd(key, args[i + 1])) throw new ArgumentException($"Duplicate option '{key}'.");
        }

        if (command == "report") return IssueReport.Write(options, Execute);
        if (command == "describe")
            return new { ok = true, commands, Renderers, support = IssueReport.Support, input = GameJson.Schema(typeof(TInput)),
                components = registry?.Describe() ?? [], resources = registry?.DescribeResources() ?? [],
                scene = SceneType == null ? registry?.DescribeScene() : GameJson.Schema(SceneType),
                replay = GameJson.Schema(typeof(Segment<TInput>[])), checks = GameJson.Schema(typeof(Checkpoint[])) };

        TGame game;
        try { game = Load(options.GetValueOrDefault("--scene", DefaultScene)); }
        catch (Exception ex) when (IsGameError(ex)) { throw new GameFailure(ex, 0, "load"); }

        try { return RunGame(game, command, options); }
        catch (Exception ex) when (IsGameError(ex))
        {
            throw new GameFailure(ex, Simulation<TInput>.FailedTick(ex) ?? game.Tick, command);
        }
    }

    private object RunGame(TGame game, string command, Dictionary<string, string> options)
    {
        if (command is "inspect" or "snapshot" && game.Components.Count == 0)
            throw new ArgumentException("This game has no registered components or resources.");
        Segment<TInput>[] replay = options.TryGetValue("--replay", out string? file)
            ? GameJson.Read<Segment<TInput>[]>(file) : [];
        if (replay.Any(segment => segment.Ticks <= 0))
            throw new InvalidDataException("Every replay segment must have positive ticks.");
        long ticks = replay.Sum(segment => (long)segment.Ticks);
        if (options.TryGetValue("--ticks", out string? count) &&
            !long.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out ticks))
            throw new ArgumentException("--ticks must be a non-negative integer.");

        if (command == "validate")
            return new { ok = true, game.TickRate, entities = game.World.Entities.Count, replayTicks = ticks };
        IGameView<TGame, TInput>? CreateView()
        {
            if (OpenView == null) return null;
            var mode = options.GetValueOrDefault("--renderer", "auto");
            if (!Renderers.Contains(mode))
                throw new ArgumentException($"Expected --renderer {string.Join('|', Renderers)}.");
            return OpenView(mode, options.GetValueOrDefault("--shader"));
        }

        if (command == "play")
        {
            using var view = CreateView();
            Action<TGame, Recording<TInput>?> play = view == null ? Play! : view.Play;
            if (!options.TryGetValue("--record", out var target))
            {
                try { play(game, null); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw new GameFailure(ex, Simulation<TInput>.FailedTick(ex) ?? game.Tick, "play");
                }
                return view == null ? new { ok = true } : new { ok = true, renderer = view.Info };
            }
            if (!string.Equals(Path.GetExtension(target), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--record requires a new .json file.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            return PlayRecorded(game, target, play, view);
        }
        string? path = options.GetValueOrDefault("--out");
        if (command == "capture" && !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("capture requires --out FILE.png.");
        if (command == "snapshot" && path != null &&
            !string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("snapshot --out requires a new .json file.");

        int index = 0;
        long end = replay.Length == 0 ? 0 : replay[0].Ticks;
        void Advance(long target)
        {
            while (game.Tick < target && !game.Finished)
            {
                if (index < replay.Length && game.Tick == end)
                {
                    index++;
                    if (index < replay.Length) end += replay[index].Ticks;
                }
                game.Step(index < replay.Length ? replay[index].Input : default);
            }
        }
        if (command == "verify")
        {
            var checks = Checks.Read(options.GetValueOrDefault("--checks")
                ?? throw new ArgumentException("verify requires --checks FILE.json."));
            foreach (var check in checks)
            {
                Advance(check.Tick);
                if (game.Tick != check.Tick) return new Mismatch(game.Tick, "tick", check.Tick, game.Tick);
                var observed = JsonNode.Parse(GameJson.Write(Inspect(game, options.GetValueOrDefault("--entity"))));
                if (Checks.Compare(game.Tick, check.Expect, observed) is { } mismatch) return mismatch;
            }
            return new { ok = true, game.Tick, checks = checks.Length, game.Finished };
        }
        Advance(ticks);
        if (command == "inspect")
        {
            var result = game.Components.Inspect(game.World, options.GetValueOrDefault("--entity"),
                options.GetValueOrDefault("--component"));
            return new { ok = true, game.TickRate, game.Tick, game.Finished, result.Entities, result.Resources,
                result.Unregistered };
        }
        if (command == "snapshot")
        {
            var bytes = game.SaveSnapshot();
            if (path != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
                using var fileStream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                fileStream.Write(bytes);
            }
            return new { ok = true, game.Tick, hash = Simulation<TInput>.HashSnapshot(bytes) };
        }
        if (command == "capture")
        {
            using var view = CreateView();
            if (view != null)
            {
                view.Capture(game, path!);
                return new { ok = true, game.Tick, image = Path.GetFullPath(path!), renderer = view.Info };
            }
            Capture!(game, path!);
            return new { ok = true, game.Tick, image = Path.GetFullPath(path!) };
        }
        // Force lazy state enumeration while the current tick is available for diagnostics.
        var state = GameJson.ToElement(Inspect(game, options.GetValueOrDefault("--entity")));
        return new { ok = true, game.TickRate, game.Tick, game.Finished, state };
    }
}
