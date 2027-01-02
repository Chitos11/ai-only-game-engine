using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>A window that can replace the current round on its update thread.</summary>
public interface ISceneWindow<TGame, TInput> : IPlayWindow<TGame, TInput>
    where TGame : Simulation<TInput> where TInput : struct
{
    void Watch(SceneWatch<TGame, TInput> watch);
}

/// <summary>Stage a consistent set of files and publish it between updates.</summary>
public sealed class SceneWatch<TGame, TInput> where TGame : Simulation<TInput> where TInput : struct
{
    private readonly WatchFiles files;
    private readonly Func<string, long, TGame> load;
    private readonly Action<TGame>? validate;
    private readonly Action<TGame, Frame2D>? draw;
    private readonly SoundAssets? sounds;
    private readonly IReadOnlyCollection<string>? modelNames;
    private bool restartReported;
    private readonly SpriteImages? fixedImages;
    private readonly ParticleProfile? particles;
    private readonly ParticleCatalog? fixedParticles;
    private readonly TextWriter output;
    private readonly string? start;
    private readonly long seed;
    private TGame active;
    private WatchRevision applied;
    private WatchRevision? rejected;
    private Replay? replay;

    public Recording<TInput> Recording { get; private set; } = new();
    public ReplayMetadata Metadata { get; private set; }
    public bool Replaying => replay != null;
    // Stage GPU resources first. The callback installs the game only if all uploads succeeded.
    internal Action<SpriteImages, Action>? ReplaceImages { get; set; }

    public SceneWatch(string path, long seed, Func<string, long, TGame> load, TextWriter output,
        out TGame game, Action<TGame>? validate = null)
        : this(path, seed, load, output, out game, validate, null, null, false, null, null) { }

    internal SceneWatch(string path, long seed, Func<string, long, TGame> load, TextWriter output, out TGame game,
        Action<TGame>? validate, string? start, ImageProfile? profile, bool watchImages,
        SoundAssets? sounds, Action<TGame, Frame2D>? draw, ParticleProfile? particles = null, ModelSource? models = null)
    {
        modelNames = models?.LoadNames();
        this.particles = particles;
        fixedParticles = watchImages ? null : particles?.Load();
        files = new(path, watchImages ? profile?.Manifest : null, watchImages ? particles : null, models);
        this.load = load;
        this.output = output;
        this.validate = validate;
        this.start = start;
        this.sounds = sounds;
        this.draw = draw;
        this.seed = seed;
        fixedImages = watchImages ? null : profile?.Load();
        applied = files.Initial();
        if (applied.Images != null) GameData.Install(files.Manifest!, applied.Images);
        if (applied.Particles != null) GameData.Install(particles!, applied.Particles);
        active = game = Build(applied);
        Metadata = ReplayMetadata.Capture(game, applied.Hash);
        this.seed = Metadata.Seed ?? seed;
    }

    private AssetNames Names(WatchRevision revision) =>
        new(files.SceneFile, revision.Images ?? fixedImages, sounds, revision.Particles ?? fixedParticles, modelNames);

    private TGame Build(WatchRevision revision)
    {
        if (start != null && revision.List == null)
            throw new ArgumentException("--start-scene requires a scene list.");
        var names = Names(revision);
        TGame game;
        try
        {
            game = revision.List == null ? load(revision.Scene, seed) :
                Simulation<TInput>.FromScenes(revision.List, json => load(json, seed), start);
        }
        catch (SceneLoadException ex)
        {
            names.Check(ex.AssetReferences, ex);
            throw;
        }
        names.Check(game.AssetReferences);
        return game;
    }

    private sealed class Replay(WatchRevision files, TGame game, ReplayMetadata metadata)
    {
        public WatchRevision Files => files;
        public bool Confirming { get; set; }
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

    private bool Detailed(WatchRevision edit) =>
        files.Manifest != null || files.ParticleFile != null || applied.List != null || edit.List != null;

    private string Line(WatchRevision edit, object result, bool replayed, Exception? failure = null)
    {
        if (!Detailed(edit)) return GameJson.Write(result);
        var body = JsonObject.Create(GameJson.ToElement(result))!;
        var changed = edit.Changes(failure == null && rejected != null && edit.Same(applied) ? rejected : applied);
        body["changedFiles"] = JsonNode.Parse(GameJson.Write(changed.Take(20).ToArray()));
        body["changedCount"] = changed.Length;
        body["replayed"] = replayed;
        if (failure != null)
        {
            var scene = (failure as SceneLoadException)?.Errors.FirstOrDefault();
            string? room = scene?.Scene != null && !scene.Path.StartsWith("$.scenes", StringComparison.Ordinal)
                ? edit.Rooms.GetValueOrDefault(scene.Scene) : null;
            bool imageError = failure is SpriteImageException or ImageManifestException or GameFailure { Error: SpriteImageException }
                || scene == null && edit.Images != null && edit.Hash == Metadata.SceneHash;
            bool particlesOnly = files.ParticleFile != null && changed.Length == 1 && changed[0] == files.ParticleFile;
            body["file"] = edit.ErrorFile ?? room ?? (particlesOnly ? files.ParticleFile : null)
                ?? (imageError ? files.ImageFile : null) ?? files.SceneFile;
            body["path"] = scene?.Path ?? (failure as ImageManifestException)?.Errors.FirstOrDefault()?.Path ??
                (failure as ParticleManifestException)?.Errors.FirstOrDefault()?.Path ??
                (failure as JsonException)?.Path ?? "$";
        }
        return GameJson.Write(body);
    }

    private string Success(WatchRevision edit, TGame game, ReplayMetadata metadata, bool replayed) =>
        Line(edit, new { ok = true, game.Tick, metadata.SceneHash, hash = game.StateHash(), game.Finished }, replayed);

    private void CheckFrame(WatchRevision edit, TGame game)
    {
        // The draw delegate can have captured its profile when the CLI was constructed.
        // Expose the staged effects only for this synchronous check, including on failure.
        if (edit.Particles != null) GameData.Install(particles!, edit.Particles);
        try
        {
            validate?.Invoke(game);
            if (draw != null) FrameQuery.Record<TGame, TInput>(game, draw, out _, edit.Images ?? fixedImages);
        }
        finally
        {
            if (applied.Particles != null) GameData.Install(particles!, applied.Particles);
        }
    }

    private void Publish(WatchRevision edit, Action install)
    {
        if (edit.Images != null)
        {
            if (ReplaceImages != null) ReplaceImages(edit.Images, install);
            else install();
            GameData.Install(files.Manifest!, edit.Images);
        }
        else install();
        if (edit.Particles != null) GameData.Install(particles!, edit.Particles);
        applied = edit;
        rejected = null;
    }

    /// <summary>Call from the update thread. Supply current for hosts that can restart or resume independently.</summary>
    public bool Pump(long milliseconds, Action<TGame, Recording<TInput>> replace, Func<TGame>? current = null) =>
        Pump(milliseconds, replace, current, out _);

    internal bool Pump(long milliseconds, Action<TGame, Recording<TInput>> replace, Func<TGame>? current,
        out bool imagesOnly)
    {
        WatchRevision? edit = replay?.Files ?? files.Poll(milliseconds);
        if (files.ModelChanged && !restartReported)
        {
            restartReported = true;
            output.WriteLine(GameJson.Write(new { ok = true, restartRequired = true, message = "Models changed. Restart play to reload them." }));
        }
        // Classify before checking for errors. A broken PNG still leaves the same game running.
        bool sameScene = replay == null && edit?.Hash == Metadata.SceneHash;
        imagesOnly = (files.Manifest != null || files.ParticleFile != null) && sameScene;
        if (edit == null) return false;
        string result;
        bool redraw = true;
        try
        {
            if (edit.Error != null)
            {
                // Keep waiting silently through temporary renames of a lone scene file.
                if (!Detailed(edit) && edit.Error is IOException or UnauthorizedAccessException) return false;
                throw edit.Error;
            }
            if (sameScene)
            {
                // Never replace the running game or its tape for an art-only edit.
                bool same = edit.Same(applied);
                if (rejected == null && (same || !Detailed(edit))) return false;
                var game = current == null ? active : current();
                redraw = !same && (edit.Images != null || edit.Particles != null);
                if (redraw)
                {
                    Names(edit).Check(game.AssetReferences);
                    CheckFrame(edit, game);
                }
                result = Success(edit, game, Metadata, false);
                if (redraw) Publish(edit, static () => { });
                else rejected = null;
            }
            else if (replay == null)
            {
                var game = Build(edit);
                var metadata = ReplayMetadata.Capture(game, edit.Hash);
                if (metadata.TickRate != Metadata.TickRate || metadata.Seed != Metadata.Seed)
                    throw new InvalidDataException("The edited scene changed the tick rate or seed.");
                replay = new(edit, game, metadata);
                return true;
            }
            else
            {
                if (!replay.Confirming)
                {
                    if (!replay.Advance(Recording.Segments)) return true;
                    CheckFrame(edit, replay.Game);
                    files.Confirm();
                    replay.Confirming = true;
                    return true;
                }
                bool? confirmed = files.Confirmed(edit);
                if (confirmed == null) return true;
                if (confirmed == false)
                {
                    replay = null;
                    return true;
                }
                result = Success(edit, replay.Game, replay.Metadata, true);
                Commit(replay, replace);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            rejected = edit;
            long tick = Simulation<TInput>.FailedTick(ex) ?? replay?.Game.Tick ?? 0;
            object failure = ex switch
            {
                SceneLoadException e => new { ok = false, e.Errors, e.ErrorCount },
                ParticleManifestException e => new { ok = false, e.Errors, e.ErrorCount },
                ImageManifestException e => new { ok = false, e.Errors, e.ErrorCount },
                JsonException e => new { ok = false, errors = new[] { new SceneError(e.Path ?? "$", e.Message) }, errorCount = 1 },
                _ => new { ok = false, tick, error = ex.Message }
            };
            result = Line(edit, failure, false, ex);
        }
        replay = null;
        output.WriteLine(result);
        output.Flush();
        return redraw;
    }

    private void Commit(Replay next, Action<TGame, Recording<TInput>> replace)
    {
        Publish(next.Files, () => replace(next.Game, next.Tape));
        active = next.Game;
        Recording = next.Tape;
        Metadata = next.Metadata;
    }
}
