using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Controls;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>Optional presentation session. Headless commands never create one.</summary>
public interface IGameView<TGame, TInput> : IDisposable where TInput : struct
{
    object Info { get; }
    void Play(TGame game, Recording<TInput>? tape);
    void Capture(TGame game, string path);
}

internal sealed class GameFailure(Exception error, long tick, string phase,
    bool? recordingSaved = null, string? recordingError = null, bool traceSaved = false) : Exception(error.Message, error)
{
    public Exception Error => InnerException!;
    public long Tick { get; } = tick;
    public string Phase { get; } = phase;
    public bool? RecordingSaved { get; } = recordingSaved;
    public string? RecordingError { get; } = recordingError;
    public bool TraceSaved { get; } = traceSaved;
}

/// <summary>Games supply the scene format, the public state and optional presentation hooks.</summary>
public sealed class GameCli<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    public required string DefaultScene { get; init; }
    public Type? SceneType { get; init; }
    public required Func<string, TGame> Load { get; init; }
    /// <summary>Optional loader for games that initialize engine.random from a CLI or replay seed.</summary>
    public Func<string, long, TGame>? LoadWithSeed { get; init; }
    /// <summary>Opt in to lists and watching by constructing a fresh game from the exact JSON text and seed.</summary>
    public Func<string, long, TGame>? LoadSceneText { get; init; }
    public required Func<TGame, string?, object> Inspect { get; init; }
    /// <summary>Use the game's registration method to discover components without loading a scene.</summary>
    public Action<ComponentRegistry>? RegisterComponents { get; init; }
    /// <summary>Optional headless collision inspection of the game at the selected tick.</summary>
    public Func<TGame, IReadOnlyDictionary<string, string>, object>? Collision { get; init; }
    /// <summary>Optional headless path and saved walk inspection at the selected tick.</summary>
    public Func<TGame, IReadOnlyDictionary<string, string>, object>? Pathfinding { get; init; }
    public UiProfile<TGame, TInput>? Ui { get; init; }
    /// <summary>Opt in to an expanding 2D canvas in both drawing callbacks and the CLI.</summary>
    public CanvasExpansion? Expansion { get; init; }
    public Action<TGame, Recording<TInput>?>? Play { get; init; }
    public WindowCommand<TGame, TInput>? Window { get; init; }
    public InputProfile<TInput>? Controls { get; init; }
    public SoundProfile<TGame, TInput>? Sounds { get; init; }
    public ParticleProfile? Particles { get; init; }
    public ModelSource? Models { get; init; }
    public SceneSource<TGame>? Scene3D { get; init; }
    public ImageProfile? Images { get; init; }
    public Action<TGame, Frame2D>? DrawFrame { get; init; }
    public RenderCommand? Render { get; init; }
    public Action<TGame, string>? Capture { get; init; }
    public string[] Renderers { get; init; } = [];
    public Func<string, string?, IGameView<TGame, TInput>>? OpenView { get; init; }

    /// <summary>Application entry point. No arguments starts an available view or displays help.</summary>
    public int RunApp(string[] args, TextWriter? output = null, TextWriter? error = null) =>
        Run(args.Length == 0 && (Window != null || Play != null || OpenView != null) ? ["play"] : args, output, error);

    public int Run(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        output ??= Console.Out;
        error ??= Console.Error;
        var diagnostics = new ReplayDiagnostics();
        try
        {
            var result = Execute(args, diagnostics, error);
            if (diagnostics.VerificationImages is { } images)
            {
                var verification = JsonObject.Create(GameJson.ToElement(result))!;
                images.Attach(verification, VerificationImages.Single);
                if (images.Error != null)
                {
                    verification["ok"] = false;
                    verification["imageError"] = images.Error;
                }
                output.WriteLine(diagnostics.Serialize(verification));
                return Math.Max(images.ExitCode, result is Mismatch ? 1 : 0);
            }
            string json = args.FirstOrDefault() == "api" ? ApiQuery.Serialize(result) : diagnostics.Serialize(result);
            if (args.FirstOrDefault() is "api" or "frame" or "frame3d" or "input" or "sound" or "perf" or "scene" or "images" or "models" or "particles" or "assets" or "collision" or "path" or "ui" or "translations" ||
                args.FirstOrDefault() == "validate" && result is JsonObject body && (body.ContainsKey("images") || body.ContainsKey("models"))) output.Write(json + "\n");
            else output.WriteLine(json);
            if (args.FirstOrDefault() == "ui" && result is JsonObject page && page["ok"]?.GetValue<bool>() == false)
                return 1;
            if (result is VerificationSummary summary) return summary.ExitCode;
            return result is Mismatch or UiRejected or TraceComparison { Ok: false } or AssetPage { Ok: false } or TranslationReport { Ok: false } ? 1 : 0;
        }
        catch (ApiQuery.NameError ex)
        {
            error.Write(ApiQuery.Serialize(ex.Details) + "\n");
            return 2;
        }
        catch (GameFailure failure) when (failure.Error is SpriteImageException sprite)
        {
            var allowed = ImageError.Suggestions(sprite.Image ?? "", sprite.Allowed);
            var body = JsonObject.Create(GameJson.ToElement(new
            {
                ok = false, error = sprite.Message, exception = sprite.GetType().Name, tick = sprite.Tick ?? failure.Tick, failure.Phase,
                sprite.Index, sprite.Entity, sprite.Image, allowed, failure.RecordingSaved, failure.RecordingError,
                issueGuide = IssueReport.Support
            }))!;
            body["allowedCount"] = sprite.Allowed.Count;
            error.Write(diagnostics.Serialize(body) + "\n");
            return 3;
        }
        catch (GameFailure failure)
        {
            var ex = failure.Error;
            var body = new
            {
                ok = false, error = ex.Message, exception = ex.GetType().Name, failure.Tick, failure.Phase,
                ex.StackTrace, failure.RecordingSaved, failure.RecordingError, issueGuide = IssueReport.Support
            };
            if (args.FirstOrDefault() == "trace")
            {
                var traceError = JsonObject.Create(GameJson.ToElement(body))!;
                traceError["traceSaved"] = failure.TraceSaved;
                error.WriteLine(diagnostics.Serialize(traceError));
            }
            else error.WriteLine(diagnostics.Serialize(body));
            return 3;
        }
        catch (SoundManifestException ex)
        {
            error.Write(diagnostics.Serialize(new
            {
                ok = false, error = ex.Message, ex.Errors, ex.ErrorCount, issueGuide = IssueReport.Support
            }) + "\n");
            return 2;
        }
        catch (ParticleManifestException ex)
        {
            error.WriteLine(diagnostics.Serialize(new
            {
                ok = false, error = ex.Message, ex.Errors, ex.ErrorCount, issueGuide = IssueReport.Support
            }));
            return 2;
        }
        catch (AssetManifestException ex)
        {
            error.Write(diagnostics.Serialize(new
            {
                ok = false, error = ex.Message, ex.Errors, ex.ErrorCount, issueGuide = IssueReport.Support
            }) + "\n");
            return 2;
        }
        catch (SceneLoadException ex)
        {
            error.WriteLine(diagnostics.Serialize(new
            {
                ok = false, error = ex.Message, ex.Errors, ex.ErrorCount, issueGuide = IssueReport.Support
            }));
            return 2;
        }
        catch (LanguageException ex)
        {
            error.Write(diagnostics.Serialize(new { ok = false, error = ex.Message, ex.Errors }) + "\n");
            return 2;
        }
        catch (UiLayoutException ex)
        {
            error.Write(diagnostics.Serialize(new { ok = false, error = ex.Message, ex.Errors }) + "\n");
            return 2;
        }
        catch (Exception ex) when (IsInputError(ex))
        {
            error.WriteLine(diagnostics.Serialize(new { ok = false, error = ex.Message, issueGuide = IssueReport.Support }));
            return 2;
        }
    }

    private static bool IsInputError(Exception ex) => ex is ArgumentException or IOException or InvalidDataException
        or UiLayoutException or LanguageException or JsonException or UnauthorizedAccessException or KeyNotFoundException or SceneLoadException or SoundManifestException or AssetManifestException or ParticleManifestException;

    private static bool IsGameError(Exception ex) => ex is not (OutOfMemoryException or GameFailure) &&
        (!IsInputError(ex) || Simulation<TInput>.FailedTick(ex) != null);

    private static object PlayRecorded(TGame game, PendingFile target, ReplayMetadata initial,
        Action<TGame, Recording<TInput>?> play, IGameView<TGame, TInput>? view, SceneWatch<TGame, TInput>? watch)
    {
        var recording = watch?.Recording ?? new Recording<TInput>();
        Exception? failure = null;
        try
        {
            try { play(game, recording); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failure = ex; }
            // A successful edit can finish earlier, replacing both the tape and the initial metadata.
            if (watch != null) (recording, initial) = (watch.Recording, watch.Metadata);
            new Replay<TInput>(recording.Segments.ToArray(), initial).Write(target.Stream);
            target.Publish();
        }
        catch (Exception writeError) when (failure != null && writeError is not OutOfMemoryException)
        {
            throw new GameFailure(failure, Simulation<TInput>.FailedTick(failure) ?? recording.Ticks,
                "play", false, writeError.Message);
        }
        if (failure != null)
            throw new GameFailure(failure, Simulation<TInput>.FailedTick(failure) ?? recording.Ticks, "play", true);
        string path = target.Path;
        return view == null ? new { ok = true, recording = path, ticks = recording.Ticks } :
            new { ok = true, recording = path, ticks = recording.Ticks, renderer = view.Info };
    }

    private bool CanDraw => DrawFrame != null || Ui != null;
    private bool CanRender => CanDraw && Render is { Fonts: not null };

    private string[] RendererNames(bool capture)
    {
        bool portable = capture ? CanRender : Window != null;
        if (!portable) return Renderers;
        bool winForms = OpenView == null && (capture ? Capture != null : Play != null);
        string name = Window?.Name ?? "sdl";
        return winForms ? [name, "winforms"] : [name, .. Renderers];
    }

    private bool UsePortable(string command, Dictionary<string, string> options)
    {
        if (command == "capture" ? !CanRender : Window == null) return false;
        if (options.TryGetValue("--renderer", out var mode)) return mode == (Window?.Name ?? "sdl");
        return !options.ContainsKey("--shader");
    }

    private IPlayWindow<TGame, TInput> OpenWindow(TGame game, bool sync, ReplayDiagnostics diagnostics)
    {
        try { return Window!.Open(game, sync, message => diagnostics.Warn("play", message)); }
        catch (Exception ex) when (Expansion == null && (Play != null || OpenView != null) && IsInputError(ex))
        {
            string legacy = OpenView != null ? "auto" : "winforms";
            throw new InvalidDataException($"{ex.Message} To use the Windows view, try play --renderer {legacy}.", ex);
        }
    }

    private string? DisabledReason(string command) => command switch
    {
        "inspect" or "snapshot" or "trace" or "diff" =>
            "Register components via GameCli.RegisterComponents. For state now use observe in verify --cases FILE.",
        "collision" => "Set GameCli.Collision to CollisionQuery2D.Read or CollisionQuery3D.Read.",
        "path" => "Set GameCli.Pathfinding to call PathQuery2D.Read with a Pathfinder2D.",
        "ui" => "Set GameCli.Ui to a UiProfile with a layout and input mapping.",
        "translations" => "Set GameCli.Ui and UiProfile.Languages.",
        "input" => "Set GameCli.Controls to an InputProfile.",
        "models" => "Set GameCli.Models to a ModelProfile.",
        "images" => "Set GameCli.Images to an ImageProfile.",
        "sound" => "Set GameCli.Sounds to a SoundProfile.",
        "particles" => "Set GameCli.Particles to a ParticleProfile.",
        "frame" => "Set GameCli.DrawFrame or GameCli.Ui.",
        "frame3d" => "Set GameCli.Scene3D with SceneProfile.Create.",
        "render" => Render?.Unavailable ?? "Set GameCli.Render and supply GameCli.DrawFrame or GameCli.Ui.",
        "play" => "Set GameCli.Window for SDL or supply a Windows build with GameCli.Play or GameCli.OpenView.",
        "capture" => "Supply a Windows build with GameCli.Capture or GameCli.OpenView.",
        _ => null
    };

    private string Usage(string command) => command switch
    {
        "api" => "api [TYPE] lists engine types or signatures. Use api --find TEXT to search names and --from N --limit N to page.",
        "overview" => "Start with files, input, state and checks. Use --full true for all details.",
        "describe" => "List schemas, repeat --section NAME or use --command NAME for one command.",
        "verify" => "Use --checks FILE with optional --replay FILE or --cases FILE [--case NAME] with checks or observe ticks. Add --render DIR to save PNGs in a new numbered subdirectory each run.",
        "render" => "Save one frame to --out NEW.png after --ticks N updates.",
        "frame" => FrameQuery.Description(Scene3D != null),
        "frame3d" => "List 3D draws by model, entity, name or state (visible, hidden, outside). " +
            "Use --at X,Y in 3D scene pixels, --groups true for totals or --detail true for transforms.",
        "perf" => PerfQuery.Description,
        "report" => "Draft a local issue in --out NEW.md. Review private data before sharing.",
        "play" => "Open the game window. Use --record NEW.json to save input.",
        "capture" => "Save a Windows view to --out NEW.png.",
        "validate" => "Check the scene, assets and optional replay before running.",
        "scene" => "Inspect scene entities, prefab contents and sources.",
        "assets" => "List scene references and filter by kind, name or entity.",
        "run" => "Advance the game by --ticks N or a replay and return its state.",
        "inspect" => "Read registered components and resources at the selected tick.",
        "snapshot" => "Hash game state and optionally save it to --out NEW.json.",
        "trace" => "Write a trace to --out NEW.jsonl. Select ticks with --from N --to N --every N.",
        "diff" => "Compare --before FILE with --after FILE or a new replay.",
        "input" => "Resolve bindings with --keys KEY,KEY or --stick X,Y.",
        "models" => "List static models or inspect one using --name NAME.",
        "images" => "List sprite images, regions and clips.",
        "particles" => "List effects or inspect one using --name NAME.",
        "sound" => "List sounds or mix a replay to --out NEW.wav.",
        "collision" => "Inspect contacts with --entity ID or test a ray with --ray.",
        "path" => "Inspect a saved walk or find a path for --entity ID with --goal.",
        "ui" => "Inspect the layout or activate a control with --press NAME.",
        "translations" => "Check language entries and font coverage.",
        _ => throw new ArgumentException($"Unknown command '{command}'. Use --help.")
    };

    private object Execute(string[] args, ReplayDiagnostics diagnostics, TextWriter? error = null)
    {
        var commands = new Dictionary<string, string[]>
        {
            ["overview"] = ["--scene", "--full"],
            ["describe"] = ["--command", "--section"],
            ["api"] = ["--find", "--from", "--limit"],
            ["report"] = ["--out", "--scene", "--replay", "--checks", "--entity", "--ticks"],
            ["verify"] = ["--scene", "--replay", "--checks", "--entity", "--cases", "--case", "--render"],
            ["validate"] = ["--scene", "--replay"],
            ["assets"] = ["--scene", "--kind", "--name", "--entity", "--unused", "--from", "--limit"],
            ["scene"] = ["--scene", "--prefab", "--entity", "--from", "--limit"],
            ["perf"] = ["--scene", "--replay", "--ticks", "--from"],
            ["run"] = ["--scene", "--replay", "--ticks", "--entity"]
        };
        ComponentRegistry? registry = null;
        if (RegisterComponents != null &&
            args.FirstOrDefault() is null or "help" or "--help" or "describe" or "inspect" or "snapshot" or "trace" or "diff")
        {
            registry = new();
            RegisterComponents(registry);
            if (registry.Count > 0)
            {
                commands["inspect"] = ["--scene", "--replay", "--ticks", "--entity", "--component"];
                commands["snapshot"] = ["--scene", "--replay", "--ticks", "--out"];
                commands["trace"] = ["--scene", "--replay", "--out", "--from", "--to", "--every", "--entity", "--fields"];
                commands["diff"] = ["--before", "--after", "--scene", "--replay"];
            }
        }
        if (Ui != null)
            commands["ui"] = ["--scene", "--replay", "--ticks", "--size", "--name", "--at", "--from", "--limit", "--press", "--submit", "--record", "--measure", "--overflow"];
        if (Scene3D != null)
            commands["frame3d"] = ["--scene", "--replay", "--ticks", "--entity", "--name", "--model", "--state",
                "--at", "--from", "--limit", "--detail", "--groups"];
        if (CanDraw)
            commands["frame"] = ["--scene", "--replay", "--ticks", "--entity", "--name", "--at", "--from", "--limit", "--detail", "--groups"];
        if (Expansion != null)
        {
            if (CanDraw) commands["frame"] = [.. commands["frame"], "--size"];
            commands["verify"] = [.. commands["verify"], "--size"];
        }
        if (CanRender)
            commands["render"] = ["--scene", "--replay", "--ticks", "--out", "--size"];
        if (Ui != null)
            foreach (var name in new[] { "ui", "frame", "render", "verify" })
                if (commands.TryGetValue(name, out var flags)) commands[name] = [.. flags, "--reveal"];
        if (Ui != null)
            foreach (var name in new[] { "ui", "frame", "render" })
                if (commands.TryGetValue(name, out var flags)) commands[name] = [.. flags, "--draft", "--text"];
        if (Pathfinding != null)
            commands["path"] = ["--scene", "--replay", "--ticks", "--entity", "--goal", "--max-visited", "--ignore", "--from", "--limit"];
        if (Collision != null)
            commands["collision"] = ["--scene", "--replay", "--ticks", "--entity", "--ray", "--layer", "--exclude", "--from", "--limit"];
        if (Controls != null) commands["input"] = ["--keys", "--stick", "--input"];
        if (Particles != null) commands["particles"] = ["--name", "--data"];
        if (Models != null) commands["models"] = ["--name", "--from", "--limit", "--data"];
        if (Images != null) commands["images"] = ["--name", "--from", "--limit", "--clip"];
        if (Sounds != null) commands["sound"] = ["--scene", "--replay", "--ticks", "--name", "--from", "--limit", "--out"];
        if (Play != null) commands["play"] = ["--scene", "--record"];
        if (Window != null) commands["play"] = ["--scene", "--record", "--renderer", "--vsync"];
        string[] renderers = RendererNames(capture: false);
        if (Capture != null)
            commands["capture"] = CanRender ? ["--scene", "--replay", "--ticks", "--out", "--renderer"] :
                ["--scene", "--replay", "--ticks", "--out"];
        if (OpenView != null)
        {
            commands["play"] = Window == null ? ["--scene", "--record", "--renderer", "--shader"] :
                ["--scene", "--record", "--renderer", "--shader", "--vsync"];
            commands["capture"] = ["--scene", "--replay", "--ticks", "--out", "--renderer", "--shader"];
        }
        if (Window != null && commands.TryGetValue("render", out var renderFlags))
            commands["render"] = [.. renderFlags, "--renderer"];
        foreach (var (name, flags) in commands.ToArray())
            if (flags.Contains("--scene") || name == "images") commands[name] = [.. flags, "--data"];
        if (Window?.Name == "sdl")
            commands["play"] = [.. commands["play"], "--drive"];
        if (Window?.Name == "sdl" && LoadSceneText != null)
            commands["play"] = [.. commands["play"], "--watch"];
        foreach (var (name, flags) in commands.ToArray())
        {
            if (flags.Contains("--replay")) commands[name] = [.. flags, "--scene-mismatch"];
            if (LoadWithSeed != null && flags.Contains("--scene")) commands[name] = [.. commands[name], "--seed"];
            if (LoadSceneText != null && flags.Contains("--scene")) commands[name] = [.. commands[name], "--start-scene"];
        }
        if (Ui?.Languages != null)
        {
            commands["translations"] = ["--data"];
            foreach (string name in new[] { "ui", "frame", "render", "verify", "play" })
                if (commands.TryGetValue(name, out var flags)) commands[name] = [.. flags, "--language"];
        }
        var audioHelp = new
        {
            enabled = Sounds != null,
            music = "SoundProfile.Music selects a WAV or Ogg Vorbis track from sounds.json. Use play with the default SDL window.",
            export = "sound --out NEW.wav mixes music and effects to stereo PCM at 48000 Hz.",
            verify = "Check music by name or null at a tick. Each case can specify startScene."
        };
        string[] Flags(string name)
        {
            if (commands.TryGetValue(name, out var flags)) return flags;
            throw new ArgumentException(DisabledReason(name) is { } reason
                ? $"Disabled command '{name}'. {reason}" : $"Unknown command '{name}'. Use --help.");
        }
        if (args.Length == 0 || args[0] is "help" or "--help")
        {
            string[] optional = ["inspect", "snapshot", "trace", "diff", "collision", "path", "ui", "translations",
                "input", "images", "sound", "particles", "frame", "render", "play", "capture"];
            var disabled = optional.Where(name => !commands.ContainsKey(name)).ToDictionary(name => name, DisabledReason);
            return new { ok = true, commands, disabled, assets = AssetQuery.Description(Ui?.Languages != null, Particles != null, Models != null), audio = new
                {
                    audioHelp.enabled, music = "WAV or Ogg Vorbis in sounds.json.",
                    export = "sound --out NEW.wav", verify = "Check music by name or null."
                },
                support = IssueReport.Support, defaultScene = DefaultScene,
                perf = "CPU timings and allocations after warmup. See describe --section perf.",
                cases = "verify --cases FILE [--case NAME]",
                workflow = commands.ContainsKey("trace") ? "Start with overview. Compare changes with trace and diff." : null,
                replay = new { formats = new[] { 1, 2 }, recordFormat = 2, sceneMismatch = "--scene-mismatch allow",
                    seed = LoadWithSeed == null ? null : new { minimum = 0, maximum = RandomStreams.MaxSeed, defaultValue = 0 } },
                renderers, captureRequires = commands.ContainsKey("capture") ? "--out FILE.png" : null };
        }
        string command = args[0];
        var allowed = Flags(command);
        string Choices() => " Allowed options are " + string.Join(", ", commands[command]) + ".";
        string? apiName = command == "api" && args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal)
            ? args[1] : null;
        // Unsupported hosts still provide a specific diagnostic for an explicit request.
        if (command == "play" && !allowed.Contains("--watch")) allowed = [.. allowed, "--watch"];
        var options = new Dictionary<string, string>();
        var sections = new List<string>();
        for (int i = apiName == null ? 1 : 2; i < args.Length; i += 2)
        {
            string key = args[i];
            if (key == "--shader" && Window != null && (command == "render" || (command is "play" or "capture") && OpenView == null))
                throw new ArgumentException("SDL uses precompiled shaders. Use a Windows D3D11 view with --renderer warp --shader FILE." + Choices());
            if (!allowed.Contains(key)) throw new ArgumentException($"Invalid option '{key}' for {command}.{Choices()}");
            if (i + 1 == args.Length || key != "--text" && (args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(args[i + 1])))
                throw new ArgumentException($"Missing value for {key}.{Choices()}");
            if (key == "--section")
            {
                sections.Add(args[i + 1]);
                continue;
            }
            if (!options.TryAdd(key, args[i + 1])) throw new ArgumentException($"Duplicate option '{key}'.{Choices()}");
        }

        if (command == "api") return ApiQuery.Read(apiName, options);
        if (sections.Count > 0 && options.ContainsKey("--command"))
            throw new ArgumentException("Use --command or --section, not both.");
        if (options.TryGetValue("--command", out var target))
            return new { ok = true, command = target, options = Flags(target), description = Usage(target) };

        bool submit = options.ContainsKey("--submit"), draft = options.ContainsKey("--draft");
        if (submit && (draft || options.ContainsKey("--press")) || (submit || draft) != options.ContainsKey("--text"))
            throw new ArgumentException("Use --submit NAME --text VALUE or --draft NAME --text VALUE. Submit cannot be combined with --press.");

        using var data = options.TryGetValue("--data", out var directory) ? new GameData(directory) : null;
        if (command == "translations")
        {
            var layout = UiLayout.Parse(File.ReadAllText(GameData.Resolve(Ui!.File)));
            return layout.ReadLanguages(Ui.Languages!, Ui.File).Check(Render?.OpenFonts, layout.Definitions);
        }
        if (options.GetValueOrDefault("--language") == "all" && command != "verify" &&
            !(command == "ui" && bool.TryParse(options.GetValueOrDefault("--overflow"), out bool overflow) && overflow))
            throw new ArgumentException("Use --language all with ui --overflow true or verify.");
        if (command is "play" or "capture" && options.TryGetValue("--renderer", out var selected))
        {
            var available = command == "play" ? renderers : RendererNames(capture: true);
            if (!available.Contains(selected))
                throw new ArgumentException($"Expected --renderer {string.Join('|', available)}.");
            if (UsePortable(command, options) && options.ContainsKey("--shader"))
                throw new ArgumentException("SDL uses precompiled shaders. Use --renderer warp --shader FILE on Windows.");
        }
        if (Expansion is { } expansion)
        {
            if (Window?.RegistersScene == true)
                throw new ArgumentException("Canvas expansion does not support registered 3D scenes with fixed-size textures.");
            if (command is "play" or "capture" && !UsePortable(command, options))
                throw new ArgumentException("Canvas expansion requires SDL. Legacy Windows renderers use a fixed canvas.");
            if (Window?.Canvas is { } canvas && canvas != expansion.Basis ||
                Ui != null && Ui.Canvas != expansion.Basis)
                throw new ArgumentException("Use the same base size for canvas expansion, the SDL window and the UI.");
            if (command is "ui" or "frame" or "verify" or "render")
                diagnostics.View = expansion.Fit(RenderCommand.Size(options.GetValueOrDefault("--size"), expansion.Basis, command));
        }
        bool watch = false;
        if (options.ContainsKey("--drive"))
        {
            if (options.ContainsKey("--watch")) throw new ArgumentException("--drive cannot be combined with --watch.");
            if (!UsePortable(command, options)) throw new ArgumentException("--drive requires the SDL window.");
        }
        if (options.TryGetValue("--watch", out var value))
        {
            const string example = "Try play --renderer sdl --scene data/level.json --watch true.";
            if (!bool.TryParse(value, out watch))
                throw new ArgumentException($"Expected --watch true or false. {example}");
            if (!options.ContainsKey("--scene") && data == null)
                throw new ArgumentException($"--watch requires an explicit --scene FILE. {example}");
            if (Window?.Name != "sdl" || !UsePortable(command, options))
                throw new ArgumentException($"--watch requires the SDL window. {example}");
            if (watch && LoadSceneText == null)
                throw new ArgumentException("This game must supply LoadSceneText to use --watch.");
        }
        if (command == "render" && options.TryGetValue("--renderer", out var renderer) && renderer != Window?.Name)
            throw new ArgumentException($"Expected --renderer {Window?.Name} for render.");
        if (command == "describe")
        {
            var description = new { ok = true, commands, assets = AssetQuery.Description(Ui?.Languages != null, Particles != null, Models != null), audio = audioHelp, renderers, support = IssueReport.Support, input = GameJson.Schema(typeof(TInput)),
                perf = PerfQuery.Description,
                components = registry?.Describe() ?? [], resources = registry?.DescribeResources() ?? [],
                scene = SceneType == null ? registry?.DescribeScene() : GameJson.Schema(SceneType),
                replay = Replay<TInput>.Schema(), checks = Checks.Schema(Sounds?.Names),
                cases = VerificationCase<TInput>.Schema(LoadWithSeed != null, Sounds?.Names) };
            if (sections.Count == 0 && Window?.Name != "sdl" && !CanDraw && Scene3D == null && Controls == null && Sounds == null && Images == null && Models == null && Particles == null && LoadSceneText == null)
                return description;
            var result = JsonObject.Create(GameJson.ToElement(description))!;
            if (Window?.Name == "sdl") result["drive"] = WindowDrive.Schema();
            if (LoadSceneText != null) result["sceneList"] = SceneList.Schema();
            if (CanDraw) result["frame"] = Usage("frame");
            if (Scene3D != null) result["frame3d"] = Usage("frame3d");
            if (commands.ContainsKey("render")) result["fonts"] = GameJson.Schema(Render!.Fonts!);
            if (Controls != null) result["inputBindings"] = InputQuery.Schema();
            if (Particles != null) result["particles"] = JsonObject.Create(GameJson.ToElement(ParticleProfile.Description));
            if (Models != null) result["models"] = Models.Schema();
            if (Images != null) result["images"] = ImageProfile.Schema();
            if (Sounds != null) result["sounds"] = SoundFiles.Schema(Sounds.Names);
            if (sections.Count == 0) return result;

            var subset = new JsonObject { ["ok"] = true };
            foreach (string name in sections.Distinct(StringComparer.Ordinal))
            {
                if (name == "ok" || !result.TryGetPropertyValue(name, out var section))
                    throw new ArgumentException($"Unknown section '{name}'. Available sections: " +
                        string.Join(", ", result.Select(pair => pair.Key).Where(key => key != "ok")) + ".");
                subset[name] = section?.DeepClone();
            }
            return subset;
        }

        if (Particles?.Images != null && Particles.Images != Images)
            throw new ArgumentException("Use the same ImageProfile in Particles and Images.");
        if (command == "models") return Models!.Query(options);
        if (command is "validate" or "frame3d" or "render" or "capture" or "play" || options.ContainsKey("--render"))
            Models?.LoadNames();
        if (command == "particles") return Particles!.Query(options);
        if (command == "input") return InputQuery.Read(Controls!, options);
        if (command == "images") return Images!.Query(options, () =>
        {
            string path = GameData.Resolve(DefaultScene);
            if (data != null && LoadSceneText != null && SceneQuery.List(path) is { } list)
                return Simulation<TInput>.FromScenes(list, text => LoadSceneText(text, 0)).TickRate;
            return (LoadWithSeed == null ? Load(path) : LoadWithSeed(path, 0)).TickRate;
        });
        if (!watch && command is "validate" or "frame" or "render" or "play" or "capture" or "perf")
        {
            Images?.Load();
            Particles?.Load();
        }
        if (command == "scene" && SceneType != null)
            throw new ArgumentException("This game uses a custom format instead of the common scene format.");
        if (command is "validate" or "play")
        {
            var state = Controls?.Load();
            if (state != null) Ui?.Actions.Validate(state);
        }

        if (options.TryGetValue("--cases", out var suite))
        {
            if (options.Keys.Any(key => key is not ("--cases" or "--case" or "--render" or "--start-scene" or "--data" or "--size" or "--reveal" or "--language")))
                throw new ArgumentException("Use --cases with --case NAME, --start-scene NAME or --render DIR.");
            return VerifyCases(suite, options.GetValueOrDefault("--case"), options.GetValueOrDefault("--start-scene"),
                diagnostics.View, options.GetValueOrDefault("--reveal"), options.GetValueOrDefault("--language"),
                options.GetValueOrDefault("--render"));
        }
        if (options.ContainsKey("--case")) throw new ArgumentException("--case requires --cases FILE.");
        using var single = options.TryGetValue("--render", out var folder)
            ? new VerificationImages(folder, [VerificationImages.Single]) : null;
        diagnostics.VerificationImages = single;

        if (options.TryGetValue("--scene-mismatch", out string? policy) &&
            (policy != "allow" || !options.ContainsKey("--replay")))
            throw new ArgumentException("Use --scene-mismatch allow with --replay FILE.");
        long seed = 0;
        if (options.TryGetValue("--seed", out string? requested) &&
            (!long.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out seed) ||
                seed > RandomStreams.MaxSeed))
            throw new ArgumentException($"Expected --seed from 0 to {RandomStreams.MaxSeed}.");
        if (command == "assets") return AssetQuery.Read(this, options, seed);
        if (command == "report")
            return IssueReport.Write(options, nested => Execute(nested, diagnostics), diagnostics);
        if (command == "diff")
        {
            if (!options.TryGetValue("--before", out var path) ||
                options.ContainsKey("--after") == options.ContainsKey("--replay"))
                throw new ArgumentException("diff requires --before FILE and exactly one of --after FILE or --replay FILE.");
            using var before = TraceFile.Open(path);
            if (options.TryGetValue("--after", out var other))
            {
                if (options.ContainsKey("--scene") || options.ContainsKey("--start-scene") || requested != null)
                    throw new ArgumentException("--scene and --seed require --replay in diff.");
                using var after = TraceFile.Open(other);
                return TraceDiff.Compare(before, after);
            }
            return StartGame(command, options, diagnostics, requested == null ? null : seed, before);
        }
        long? requestedSeed = requested == null ? null : seed;
        if (command == "perf")
        {
            // Match window rendering. Only the display list's capacity carries over to the fresh game.
            var frame = new Frame2D { Images = Images?.Load() };
            StartGame(command, options, new ReplayDiagnostics(), requestedSeed, perf: new(frame, warmup: true));
            return StartGame(command, options, new ReplayDiagnostics(), requestedSeed, perf: new(frame, warmup: false));
        }
        return StartGame(command, options, diagnostics, requestedSeed, watchOutput: watch ? error : null);
    }

    private VerificationSummary VerifyCases(string path, string? selected, string? start, CanvasView? view,
        string? reveal, string? language, string? folder)
    {
        var cases = VerificationCase<TInput>.Read(path, selected, LoadWithSeed != null, Sounds?.Names);
        using var images = folder == null ? null : new VerificationImages(folder, cases.Select(c => c.Name));
        var results = new JsonObject[cases.Length];
        int failed = 0, exitCode = 0;
        for (int i = 0; i < cases.Length; i++)
        {
            var test = cases[i];
            if (start != null) test.Options.TryAdd("--start-scene", start);
            if (reveal != null) test.Options.Add("--reveal", reveal);
            if (language != null) test.Options.Add("--language", language);
            var diagnostics = new ReplayDiagnostics { View = view, VerificationImages = images };
            var observations = test.Observe.Length > 0 ? new JsonArray() : null;
            JsonObject row;
            int code;
            try
            {
                var result = StartGame("verify", test.Options, diagnostics, test.Seed, test: test,
                    observations: observations);
                row = JsonObject.Create(GameJson.ToElement(result))!;
                row.Remove("issueGuide");
                images?.Attach(row, test.Name);
                code = result is Mismatch ? 1 : 0;
            }
            catch (GameFailure failure)
            {
                row = new JsonObject
                {
                    ["ok"] = false, ["tick"] = failure.Tick, ["phase"] = failure.Phase,
                    ["exception"] = failure.Error.GetType().Name, ["error"] = failure.Message,
                    ["retry"] = new JsonArray("verify", "--cases", path, "--case", test.Name)
                };
                if (start != null)
                {
                    var retry = row["retry"]!.AsArray();
                    retry.Add("--start-scene");
                    retry.Add(start);
                }
                if (reveal != null)
                {
                    var retry = row["retry"]!.AsArray();
                    retry.Add("--reveal");
                    retry.Add(reveal);
                }
                if (language != null)
                {
                    var retry = row["retry"]!.AsArray();
                    retry.Add("--language");
                    retry.Add(language);
                }
                if (view is { Window: var window })
                {
                    var retry = row["retry"]!.AsArray();
                    retry.Add("--size");
                    retry.Add($"{window.Width}x{window.Height}");
                }
                code = 3;
            }
            catch (Exception ex) when (IsInputError(ex))
            {
                row = new JsonObject { ["ok"] = false, ["error"] = ex.Message };
                code = 2;
            }
            row["name"] = test.Name;
            if (observations != null) row["observations"] = observations;
            diagnostics.AddDetails(row);
            results[i] = row;
            if (code != 0) failed++;
            exitCode = Math.Max(code, exitCode);
        }
        return new(results, failed, Math.Max(exitCode, images?.ExitCode ?? 0)) { ImageError = images?.Error };
    }

    private object StartGame(string command, Dictionary<string, string> options, ReplayDiagnostics diagnostics,
        long? requestedSeed, TraceFile? before = null, VerificationCase<TInput>? test = null,
        JsonArray? observations = null, PerfQuery? perf = null, TextWriter? watchOutput = null)
    {
        // Resolve the recording before construction so the loader gets the right seed and a
        // changed scene is diagnosed even if it no longer passes game-specific validation.
        Replay<TInput>? replay = null;
        if (options.TryGetValue("--replay", out var file))
        {
            try { replay = Replay<TInput>.Read(file); }
            catch (InvalidDataException ex) { throw new ReplayMismatch("format", ex.Message); }
        }
        var recorded = replay?.Metadata;
        if (recorded != null && requestedSeed != null)
            ReplayDiagnostics.CheckSeed(recorded.Seed, requestedSeed);
        long seed = recorded?.Seed ?? requestedSeed ?? 0;
        string scene = options.GetValueOrDefault("--scene", GameData.Resolve(DefaultScene));
        var list = watchOutput == null && LoadSceneText != null && File.Exists(scene) ? SceneQuery.List(scene) : null;
        string? start = options.GetValueOrDefault("--start-scene");
        if (start != null && list == null && watchOutput == null) throw new ArgumentException("--start-scene requires a scene list.");
        if (recorded?.StartScene != null && start != null && recorded.StartScene != start)
            throw new ReplayMismatch("startScene", $"Replay startScene '{recorded.StartScene}' differs from '{start}'.");
        string? hash = list?.Hash;
        if (recorded != null || (options.ContainsKey("--record") && watchOutput == null) || command is "trace" or "diff" ||
            command == "validate" && replay == null)
        {
            // Some legacy loaders accept a logical scene name without a backing file.
            hash ??= File.Exists(scene) ? SceneHash.FromFile(scene) : SceneHash.Compute(Encoding.UTF8.GetBytes(scene));
            if (recorded != null)
                diagnostics.CheckScene(recorded, hash, list, options.ContainsKey("--scene-mismatch"));
        }

        bool checkAssets = command is "validate" or "play";
        var audio = checkAssets ? Sounds?.Assets() : null;
        var names = checkAssets && watchOutput == null ? new AssetNames(scene, Images?.Load(), audio, Particles?.Load(), Models?.LoadNames()) : null;

        TGame Checked(Func<TGame> load)
        {
            TGame result;
            try { result = load(); }
            catch (SceneLoadException ex)
            {
                names?.Check(ex.AssetReferences, ex);
                throw;
            }
            names?.Check(result.AssetReferences);
            return result;
        }

        TGame game;
        SceneWatch<TGame, TInput>? watch = null;
        try
        {
            if (list != null)
                game = Checked(() => Simulation<TInput>.FromScenes(list, json => LoadSceneText!(json, seed), recorded?.StartScene ?? start));
            else if (watchOutput != null)
                watch = new(scene, seed, LoadSceneText!, watchOutput, out game, null, start,
                    Images, options.ContainsKey("--data"), audio, Drawing(null), Particles, Models);
            else game = Checked(() => LoadWithSeed == null ? Load(scene) : LoadWithSeed(scene, seed));
        }
        catch (Exception ex) when (IsGameError(ex)) { throw new GameFailure(ex, 0, "load"); }

        try
        {
            if (command == "overview")
                return OverviewQuery.Read<TInput>(scene, options, game, Inspect(game, null), CanRender,
                    LoadWithSeed != null, Sounds?.Names);
            var initial = watch?.Metadata ?? (hash == null ? null : ReplayMetadata.Capture(game, hash));
            if (recorded != null) diagnostics.CheckGame(recorded, initial!);
            var result = RunGame(game, command, options, replay?.Inputs ?? test?.Inputs ?? [], initial, diagnostics, before,
                test, observations, perf, watch, audio);
            return list != null && result is not UiRejected &&
                command is "ui" or "run" or "inspect" or "snapshot" or "trace" or "frame" or "frame3d" or "scene" or "validate" or "collision" or "path"
                ? SceneQuery.WithScene(game, command, result) : result;
        }
        catch (Exception ex) when (IsGameError(ex))
        {
            throw new GameFailure(ex, Simulation<TInput>.FailedTick(ex) ?? game.Tick, command);
        }
    }

    private Action<TGame, Frame2D>? Drawing(CanvasView? view, UiSession<TGame, TInput>? ui = null)
    {
        if (ui == null && (DrawFrame == null || Expansion == null)) return DrawFrame;
        var fitted = view ?? Expansion?.Fit(Expansion.Basis);
        return (game, frame) =>
        {
            frame.View = fitted;
            if (DrawFrame != null) DrawFrame(game, frame);
            else frame.Begin(ui!.Canvas.Width, ui.Canvas.Height);
            ui?.Draw(game, frame);
        };
    }

    // Do not retain the first frame's textures on the play stack after a watched replacement.
    private void CheckFirstFrame(TGame game)
    {
        if ((Images != null || Particles != null) && DrawFrame != null)
            FrameQuery.Record<TGame, TInput>(game, Drawing(null)!, out _, Images?.Load());
    }

    private object RunGame(TGame game, string command, Dictionary<string, string> options,
        Segment<TInput>[] replay, ReplayMetadata? initial, ReplayDiagnostics diagnostics, TraceFile? before,
        VerificationCase<TInput>? test, JsonArray? observations, PerfQuery? perf, SceneWatch<TGame, TInput>? watch,
        SoundAssets? audio)
    {
        if (command == "scene") return SceneQuery.Read(game, options);
        if (command is "inspect" or "snapshot" or "trace" or "diff" && game.Components.Count == 0)
            throw new ArgumentException("This game has no registered components or resources.");
        long ticks = replay.Sum(segment => (long)segment.Ticks);
        if (options.TryGetValue("--ticks", out string? count) &&
            !long.TryParse(count, NumberStyles.None, CultureInfo.InvariantCulture, out ticks))
            throw new ArgumentException("--ticks must be a non-negative integer.");

        var fitted = diagnostics.View ?? Expansion?.Fit(Expansion.Basis);
        using var ui = Ui == null ? null : new UiSession<TGame, TInput>(Ui)
        {
            View = fitted, Reveal = options.GetValueOrDefault("--reveal"), Render = Render,
            Draft = options.GetValueOrDefault("--draft"), Text = options.GetValueOrDefault("--text"),
            StrictText = command == "play", Language = options.GetValueOrDefault("--language")
        };
        if (ui?.Language != null) _ = ui.Layout;
        var draw = Drawing(fitted, ui);
        if (command == "validate")
        {
            ui?.Inspect(game);
            if (Expansion is { } expansion && draw != null)
            {
                // Record both aspect ratios in memory. No SDL window or graphics device is needed.
                static int Grow(int axis) => (int)Math.Min(int.MaxValue, 2L * axis);
                var basis = expansion.Basis;
                void Probe(System.Drawing.Size window)
                {
                    var view = expansion.Fit(window);
                    if (ui != null) ui.View = view;
                    FrameQuery.Record<TGame, TInput>(game, Drawing(view, ui)!, out _, Images?.Load());
                }
                Probe(new(Grow(basis.Width), basis.Height));
                Probe(new(basis.Width, Grow(basis.Height)));
            }
            if (Sounds?.Music != null) new SoundLog(Sounds.Names).Select(game.Tick, Sounds.Start(game).Music, audio!);
            // An explicit v1 replay keeps its original response byte for byte.
            int entities = game.World.Entities.Count;
            object result = initial == null ? new { ok = true, game.TickRate, entities, replayTicks = ticks } :
                new { ok = true, game.TickRate, entities, replayTicks = ticks, initial.SceneHash };
            // An untouched starter ships an empty manifest and keeps the original response.
            int countImages = Images?.Load().Entries.Count ?? 0;
            if (countImages == 0 && Models == null && Particles == null && Ui?.Languages == null) return result;
            var validation = JsonObject.Create(GameJson.ToElement(result))!;
            if (Particles != null) validation["particles"] = Particles.Load().Names.Count;
            if (Models != null) validation["models"] = Models.LoadNames().Count;
            if (countImages != 0) validation["images"] = countImages;
            if (ui?.Layout.Translations is { } languages) validation["missingTranslations"] = languages.MissingCount;
            return validation;
        }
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
            bool interactive = UsePortable(command, options);
            if (!interactive && audio?.Music.Count > 0)
                diagnostics.Warn("play", "Background music requires --renderer sdl.");
            if (options.ContainsKey("--vsync") && !interactive)
                throw new ArgumentException($"Use --vsync with --renderer {Window!.Name}.");
            if (!bool.TryParse(options.GetValueOrDefault("--vsync", "true"), out bool sync))
                throw new ArgumentException("Expected --vsync true or false.");
            var target = options.GetValueOrDefault("--record");
            if (target != null && !string.Equals(Path.GetExtension(target), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--record requires a new .json file.");
            var script = options.TryGetValue("--drive", out string? drive) ? WindowDrive.Read(drive) : null;
            CheckFirstFrame(game);
            using var pending = target == null ? null : new PendingFile(target, "--record");
            using var window = interactive ? OpenWindow(game, sync, diagnostics) : null;
            if (script != null)
            {
                if (window is not IDrivenWindow<TGame> driven)
                    throw new ArgumentException("This window does not support --drive.");
                driven.Drive(script, current => GameJson.ToElement(Inspect(current, null)));
            }
            if (ui != null || Expansion != null)
            {
                if (window is not IUiWindow<TGame, TInput> host)
                    throw new ArgumentException(Expansion == null ? "UI play requires an SDL window." :
                        "Canvas expansion requires an SDL window.");
                host.Ui = ui;
                host.Expansion = Expansion;
            }
            if (watch != null)
            {
                if (window is not ISceneWindow<TGame, TInput> editable)
                    throw new ArgumentException("This window cannot replace its game for --watch.");
                editable.Watch(watch);
            }
            using var view = interactive ? null : CreateView();
            Action<TGame, Recording<TInput>?> play = window != null ? (_, tape) => window.Play(tape) :
                view == null ? Play! : view.Play;
            object Result(object original)
            {
                if (window == null) return original;
                game = window.Game;
                var body = JsonObject.Create(GameJson.ToElement(original))!;
                body["driver"] = window.Driver;
                body["device"] = window.Device;
                body["vsync"] = window.Vsync;
                body["tick"] = game.Tick;
                if (game.Scene != null) body["scene"] = game.Scene;
                body["finished"] = game.Finished;
                body["state"] = JsonNode.Parse(State().GetRawText());
                body["hash"] = game.StateHash();
                return body;
            }
            if (pending == null)
            {
                try { play(game, watch?.Recording); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    throw new GameFailure(ex, Simulation<TInput>.FailedTick(ex) ?? window?.Game.Tick ?? game.Tick, "play");
                }
                return Result(view == null ? new { ok = true } : new { ok = true, renderer = view.Info });
            }
            return Result(PlayRecorded(game, pending, initial!, play, view, watch));
        }
        string? path = options.GetValueOrDefault("--out");
        if (command == "render" && !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("render requires --out FILE.png.");
        if (command == "capture" && !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("capture requires --out FILE.png.");
        if (command == "snapshot" && path != null &&
            !string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("snapshot --out requires a new .json file.");

        int index = 0;
        long end = replay.Length == 0 ? 0 : replay[0].Ticks;
        TInput NextInput()
        {
            if (index < replay.Length && game.Tick == end)
            {
                index++;
                if (index < replay.Length) end += replay[index].Ticks;
            }
            return index < replay.Length ? replay[index].Input : default;
        }
        if (perf != null)
        {
            if (!long.TryParse(options.GetValueOrDefault("--from", "0"), NumberStyles.None, CultureInfo.InvariantCulture, out long from))
                throw new ArgumentException("--from must be a non-negative integer.");
            return perf.Measure<TGame, TInput>(game, NextInput, ticks, from, draw, diagnostics);
        }
        if (command is "trace" or "diff")
        {
            var selection = before?.Header.Selection ?? TraceSelection.Parse(options, ticks);
            var run = new TraceRun<TInput>(game, NextInput, initial!, selection);
            return before == null ? run.Write(path, diagnostics) : TraceDiff.Compare(before, run);
        }
        Checkpoint[] checks = [];
        SoundLog? log = null;
        if (command == "verify")
        {
            checks = options.TryGetValue("--checks", out var checkFile) ? Checks.Read(checkFile, Sounds?.Names) :
                test == null ? throw new ArgumentException("verify requires --checks FILE.json.") : test.InlineChecks ?? [];
            if (checks.Any(check => check.Sound != null || check.Music.ValueKind != JsonValueKind.Undefined))
                log = new SoundLog(Sounds!.Names);
        }
        else if (command == "sound") log = SoundLog.Query(Sounds!.Names, options);
        var assetsForLog = log == null ? null : Sounds!.Assets();
        var track = log == null ? null : Sounds!.Start(game);
        using var export = command == "sound" && path != null ? new WaveExport(path, game.TickRate, assetsForLog!) : null;
        if (track != null)
        {
            log!.Select(game.Tick, track.Music, assetsForLog!);
            export?.At(game.Tick, track.Music, []);
        }
        Recording<TInput>? tape = command == "ui" && options.ContainsKey("--record") ? new() : null;
        void Advance(long target)
        {
            while (game.Tick < target && !game.Finished)
            {
                var input = NextInput();
                game.Step(input);
                tape?.Append(input);
                // A rule can corrupt state between requested ticks. Check every CLI update.
                if (track != null)
                {
                    var requests = track.Collect(checkpoint: true);
                    log!.Record(game.Tick, requests);
                    log.Select(game.Tick, track.Music, assetsForLog!);
                    export?.At(game.Tick, track.Music, requests);
                }
            }
        }
        JsonElement State() => GameJson.ToElement(Inspect(game, options.GetValueOrDefault("--entity")));
        RenderResult SaveFrame(string image, out bool hashChecked, out int width, out int height)
        {
            if (!CanRender) throw new InvalidDataException(DisabledReason("render"));
            var frame = FrameQuery.Record<TGame, TInput>(game, draw!, out hashChecked, Images?.Load());
            if (ui?.Layout.TextError is { } error) throw new InvalidDataException(error);
            var output = fitted?.Window ?? RenderCommand.Size(options.GetValueOrDefault("--size"), new(frame.Width, frame.Height), "render");
            width = output.Width;
            height = output.Height;
            var info = Render!.Save(game, frame, width, height, image);
            foreach (string warning in info.Warnings) diagnostics.Warn("render", warning);
            return info;
        }
        if (command == "verify")
        {
            var result = Checks.Verify(game, Advance, State, checks, test?.Observe ?? [], observations,
                draw == null ? null : () => FrameQuery.Record<TGame, TInput>(game, draw, out _, Images?.Load()), log,
                ui == null ? null : () => ui.Layout);
            diagnostics.VerificationImages?.Capture(test?.Name ?? VerificationImages.Single,
                file => SaveFrame(file, out _, out _, out _));
            if (ui == null || result is Mismatch) return result;
            var body = JsonObject.Create(GameJson.ToElement(result))!;
            body["hash"] = game.StateHash();
            if (Ui?.Languages != null && (ui.Language != null || checks.Any(c => c.Frame != null)))
            {
                if (ui.Layout.AllLanguages) body["languages"] = JsonArray.Create(GameJson.ToElement(ui.Layout.Translations!.Codes));
                else body["language"] = ui.Layout.Language;
            }
            return body;
        }
        Advance(ticks);
        if (command == "ui") return UiQuery.Read(ui!, game, options, State, NextInput, tape, initial);
        if (command == "path") return Pathfinding!(game, options);
        if (command == "collision") return Collision!(game, options);
        if (command == "sound") return log!.Result(game.Tick, assetsForLog!.Music.Count > 0, export?.Finish(game.Tick));
        if (command == "frame3d")
            return Scene3D!.Query(game, game.World, game.Tick, options, action => FrameQuery.Record(game, action));
        if (command == "frame") return FrameQuery.Read<TGame, TInput>(game, draw!, options, Images?.Load(), Scene3D != null);
        if (command == "render" || command == "capture" && UsePortable(command, options))
        {
            string image = Path.GetFullPath(path!);
            var current = State();
            var info = SaveFrame(image, out bool hashChecked, out int width, out int height);
            return new
            {
                ok = true, game.Tick, game.Finished, state = current, hashChecked, image, width, height,
                info.Driver, info.Device, info.SkippedText, info.TruncatedLines, info.MissingFonts,
                info.MissingCodePoints, info.Fallbacks, info.SyntheticBoldFonts
            };
        }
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
            CheckFirstFrame(game);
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
        var state = State();
        if (ui != null) return new { ok = true, game.TickRate, game.Tick, game.Finished, state, hash = game.StateHash() };
        return new { ok = true, game.TickRate, game.Tick, game.Finished, state };
    }
}
