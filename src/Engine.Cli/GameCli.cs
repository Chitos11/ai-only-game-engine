using System.Globalization;
using System.Text.Json;
using Engine.Core;

namespace Engine.Cli;

/// <summary>Games supply the scene format, the public state and optional presentation hooks.</summary>
public sealed class GameCli<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    public required string DefaultScene { get; init; }
    public required Func<string, TGame> Load { get; init; }
    public required Func<TGame, string?, object> Inspect { get; init; }
    public Action<TGame, Recording<TInput>?>? Play { get; init; }
    public Action<TGame, string>? Capture { get; init; }

    public int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        output ??= Console.Out;
        error ??= Console.Error;
        try
        {
            output.WriteLine(GameJson.Write(Execute(args)));
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException
            or JsonException or UnauthorizedAccessException or KeyNotFoundException)
        {
            error.WriteLine(GameJson.Write(new { ok = false, error = ex.Message }));
            return 2;
        }
    }

    private object Execute(string[] args)
    {
        var commands = new Dictionary<string, string[]>
        {
            ["validate"] = ["--scene", "--replay"],
            ["run"] = ["--scene", "--replay", "--ticks", "--entity"]
        };
        if (Play != null) commands["play"] = ["--scene", "--record"];
        if (Capture != null) commands["capture"] = ["--scene", "--replay", "--ticks", "--out"];
        if (args.Length == 0 || args[0] is "help" or "--help")
            return new { ok = true, commands, defaultScene = DefaultScene,
                captureRequires = Capture == null ? null : "--out FILE.png" };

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

        var game = Load(options.GetValueOrDefault("--scene", DefaultScene));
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
        if (command == "play")
        {
            if (!options.TryGetValue("--record", out var target))
            {
                Play!(game, null);
                return new { ok = true };
            }
            if (!string.Equals(Path.GetExtension(target), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--record requires a new .json file.");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
            using var stream = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            var recording = new Recording<TInput>();
            Play!(game, recording);
            using var writer = new StreamWriter(stream);
            writer.WriteLine(GameJson.Write(recording.Segments));
            return new { ok = true, recording = Path.GetFullPath(target), ticks = recording.Ticks };
        }
        string? path = options.GetValueOrDefault("--out");
        if (command == "capture" && !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("capture requires --out FILE.png.");

        foreach (var segment in replay)
        {
            for (int i = 0; i < segment.Ticks && game.Tick < ticks && !game.Finished; i++)
                game.Step(segment.Input);
            if (game.Tick == ticks || game.Finished) break;
        }
        // The neutral value is also used after the end of a short recording.
        while (game.Tick < ticks && !game.Finished) game.Step(default);
        if (command == "capture")
        {
            Capture!(game, path!);
            return new { ok = true, game.Tick, image = Path.GetFullPath(path!) };
        }
        var state = Inspect(game, options.GetValueOrDefault("--entity"));
        return new { ok = true, game.TickRate, game.Tick, game.Finished, state };
    }
}
