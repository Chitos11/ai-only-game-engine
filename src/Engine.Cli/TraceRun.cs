using System.Text;
using Engine.Core;

namespace Engine.Cli;

internal sealed class TraceRun<TInput>(Simulation<TInput> game, Func<TInput> nextInput,
    ReplayMetadata metadata, TraceSelection selection) : TraceSource(new(1, metadata.EngineVersion,
        metadata.GameVersion, metadata.SceneHash, metadata.TickRate, metadata.Seed, selection)) where TInput : struct
{
    private readonly TraceFilter _filter = new(selection, game.Components);
    private Exception? _failure;

    public override IEnumerable<TraceFrame> Frames()
    {
        TInput input = default;
        TraceFrame? pending = null;
        while (true)
        {
            bool finished = false;
            try { finished = game.Finished; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _failure = ex; }
            if (_failure != null)
            {
                End = new(game.Tick, "exception", _failure.GetType().Name);
                if (pending != null) yield return pending;
                yield break;
            }
            bool final = finished || game.Tick >= selection.To;
            if (game.Tick >= selection.From || final)
            {
                // Validate the whole world before selecting. Keep the previous unsampled tick in
                // case the next update fails after mutating the world.
                string hash = game.StateHash();
                var state = game.Components.Inspect(game.World);
                var frame = _filter.Select(game.Tick, game.Tick == 0 ? null : GameJson.ToElement(input), hash, state);
                if (game.Scene != null) frame = frame with { Scene = game.Scene, SceneStartTick = game.SceneStartTick };
                if (final || (game.Tick - selection.From) % selection.Every == 0)
                {
                    pending = null;
                    yield return frame;
                }
                else pending = frame;
            }
            if (final)
            {
                End = new(game.Tick, finished ? "finished" : "range");
                yield break;
            }

            input = nextInput();
            try { game.Step(input); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _failure = ex; }
            if (_failure != null)
            {
                End = new(Simulation<TInput>.FailedTick(_failure) ?? game.Tick + 1, "exception", _failure.GetType().Name);
                if (pending != null) yield return pending;
                yield break;
            }
        }
    }

    public object Write(string? path, ReplayDiagnostics diagnostics)
    {
        if (path == null || !string.Equals(Path.GetExtension(path), ".jsonl", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("trace requires --out NEW-FILE.jsonl.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        long ticks = 0;
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" })
            {
                writer.WriteLine(GameJson.Write(Header));
                foreach (var frame in Frames())
                {
                    writer.WriteLine(GameJson.Write(frame));
                    ticks++;
                }
                if (_failure == null) _filter.CheckResult(diagnostics);
                writer.WriteLine(GameJson.Write(End));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            File.Delete(path);
            if (_failure != null) throw new GameFailure(_failure, End.Tick, "trace", traceSaved: false);
            throw;
        }
        if (_failure != null) throw new GameFailure(_failure, End.Tick, "trace", traceSaved: true);
        return new { ok = true, ticks, End.Tick, End.Reason, file = Path.GetFullPath(path) };
    }
}
