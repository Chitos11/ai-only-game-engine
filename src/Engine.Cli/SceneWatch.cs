using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Engine.Core;

namespace Engine.Cli;

/// <summary>A window that can replace the current round on its update thread.</summary>
public interface ISceneWindow<TGame, TInput> : IPlayWindow<TGame, TInput>
    where TGame : Simulation<TInput> where TInput : struct
{
    void Watch(SceneWatch<TGame, TInput> watch);
}

/// <summary>Only the scene document is polled. File timestamps and directory events are irrelevant.</summary>
internal sealed class SceneFile(string path, string initial)
{
    private string? previous = initial;
    private string? consumed = initial;
    private Task<string?>? read;
    private long next;

    private string? Read()
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // At most one read in flight. Even on an idle frame, don't wait on a busy editor.
    public string? Poll(long now)
    {
        if (read == null)
        {
            if (now < next) return null;
            read = Task.Run(Read);
        }
        if (!read.IsCompleted) return null;
        var text = read.GetAwaiter().GetResult();
        read = null;
        next = now + 125;
        var last = previous;
        previous = text;
        if (text == null || text != last || text == consumed) return null;
        return consumed = text;
    }

    public bool Confirm(string text)
    {
        string? latest = Read();
        if (latest == text) return true;
        // The old snapshot may reappear after a temporary rename. Allow it to be retried.
        previous = null;
        consumed = null;
        if (latest == null) throw new IOException("Could not confirm the edited scene. Waiting for the file.");
        return false;
    }
}

/// <summary>Prepare an isolated round, then publish game, inputs and metadata together between updates.</summary>
public sealed class SceneWatch<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    private readonly SceneFile file;
    private readonly Func<string, long, TGame> load;
    private readonly Action<TGame>? validate;
    private readonly TextWriter output;
    private readonly long seed;
    private TGame active;
    private bool failed;
    private Replay? replay;

    public Recording<TInput> Recording { get; private set; } = new();
    public ReplayMetadata Metadata { get; private set; }
    public bool Replaying => replay != null;

    public SceneWatch(string path, long seed, Func<string, long, TGame> load, TextWriter output,
        out TGame game, Action<TGame>? validate = null)
    {
        path = Path.GetFullPath(path);
        string text = File.ReadAllText(path);
        file = new(path, text);
        this.load = load;
        this.output = output;
        this.validate = validate;
        active = game = load(text, seed);
        Metadata = ReplayMetadata.Capture(game, Hash(text));
        this.seed = Metadata.Seed ?? seed;
    }

    private static string Hash(string text) => SceneHash.Compute(Encoding.UTF8.GetBytes(text));

    private sealed class Replay(string text, TGame game, ReplayMetadata metadata)
    {
        public string Text => text;
        public TGame Game => game;
        public ReplayMetadata Metadata => metadata;
        public Recording<TInput> Tape { get; } = new();
        private int index, offset;

        public bool Advance(IReadOnlyList<Segment<TInput>> segments)
        {
            long start = Stopwatch.GetTimestamp();
            for (int i = 0; index < segments.Count && !game.Finished; i++)
            {
                if (i == 256 || Stopwatch.GetElapsedTime(start).TotalMilliseconds >= 4) return false;
                var segment = segments[index];
                game.Step(segment.Input);
                Tape.Append(segment.Input);
                if (++offset == segment.Ticks)
                {
                    index++;
                    offset = 0;
                }
            }
            return true;
        }
    }

    private static string Success(TGame game, ReplayMetadata metadata) => GameJson.Write(new
    {
        ok = true, game.Tick, metadata.SceneHash, hash = game.StateHash(), game.Finished
    });

    /// <summary>Call from the update thread. Supply current for hosts that can restart or resume independently.</summary>
    public bool Pump(long milliseconds, Action<TGame, Recording<TInput>> replace, Func<TGame>? current = null)
    {
        string result;
        try
        {
            if (replay == null)
            {
                if (file.Poll(milliseconds) is not string text) return false;
                string hash = Hash(text);
                if (hash == Metadata.SceneHash)
                {
                    if (!failed || !file.Confirm(text)) return false;
                    // Acknowledge the corrected file without replaying or interrupting live input.
                    result = Success(current == null ? active : current(), Metadata);
                    failed = false;
                    output.WriteLine(result);
                    output.Flush();
                    return false;
                }
                var game = load(text, seed);
                var metadata = ReplayMetadata.Capture(game, hash);
                if (metadata.TickRate != Metadata.TickRate || metadata.Seed != Metadata.Seed)
                    throw new InvalidDataException("The edited scene changed the tick rate or seed.");
                replay = new(text, game, metadata);
                return true;
            }
            if (!replay.Advance(Recording.Segments)) return true;
            var next = replay.Game;
            validate?.Invoke(next);
            result = Success(next, replay.Metadata);
            if (!file.Confirm(replay.Text))
            {
                replay = null;
                return true;
            }
            replace(next, replay.Tape);
            active = next;
            Recording = replay.Tape;
            Metadata = replay.Metadata;
            failed = false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            failed = true;
            long tick = Simulation<TInput>.FailedTick(ex) ?? replay?.Game.Tick ?? 0;
            result = ex switch
            {
                SceneLoadException e => GameJson.Write(new { ok = false, e.Errors, e.ErrorCount }),
                JsonException e => GameJson.Write(new { ok = false, errors = new[] { new SceneError(e.Path ?? "$", e.Message) }, errorCount = 1 }),
                _ => GameJson.Write(new { ok = false, tick, error = ex.Message })
            };
        }
        replay = null;
        output.WriteLine(result);
        output.Flush();
        return true;
    }
}
