using System.Security.Cryptography;
using System.Text;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>One read of the entire input set. Only the reader writes it, before publication.</summary>
internal sealed class WatchRevision
{
    public string Scene { get; set; } = "";
    public SceneList? List { get; set; }
    public string Hash { get; set; } = "";
    public ParticleCatalog? Particles { get; set; }
    public SpriteImages? Images { get; set; }
    public Dictionary<string, string> Rooms { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
    public Exception? Error { get; set; }
    public string? ErrorFile { get; set; }

    public bool Same(WatchRevision other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (Files.Count != other.Files.Count || Error?.Message != other.Error?.Message || ErrorFile != other.ErrorFile)
            return false;
        foreach (var (path, value) in Files)
            if (other.Files.GetValueOrDefault(path) != value) return false;
        return true;
    }

    public string[] Changes(WatchRevision before) => Files.Keys.Union(before.Files.Keys, StringComparer.Ordinal)
        .Where(file => Files.GetValueOrDefault(file) != before.Files.GetValueOrDefault(file))
        .Order(StringComparer.Ordinal).ToArray();
}

/// <summary>Serial worker. Reuse only the PNGs referenced by the most recent scan.</summary>
internal sealed class WatchFiles
{
    private sealed record Picture(long Size, DateTime Time, string Hash, PngImage? Pixels, string? Error);
    private Dictionary<string, Picture> pictures = new(StringComparer.Ordinal);
    private readonly string scene;
    private readonly string directory;
    private readonly string root;
    private WatchRevision? previous, consumed;
    private Task<WatchRevision>? read;
    private long next;

    public string? Manifest { get; }
    public string SceneFile { get; }
    public string? ImageFile { get; }

    public string? ParticleFile { get; }
    private readonly bool particleImages;
    private readonly FileInfo[] modelFiles;
    private (long Size, DateTime Time)[]? initialModels;
    private volatile bool modelChanged;
    public bool ModelChanged => modelChanged;

    public WatchFiles(string path, string? images, ParticleProfile? particles = null, ModelSource? models = null)
    {
        modelFiles = models?.Files().Select(path => new FileInfo(path)).ToArray() ?? [];
        scene = Path.GetFullPath(path);
        directory = Path.GetDirectoryName(scene)!;
        Manifest = images == null ? null : Path.GetFullPath(images);
        string? art = Manifest ?? particles?.Manifest;
        root = art == null ? directory : Path.GetDirectoryName(Path.GetFullPath(art))!;
        ParticleFile = particles == null ? null : Relative(Path.GetFullPath(particles.Manifest));
        particleImages = particles?.Images != null;
        SceneFile = Relative(scene);
        ImageFile = Manifest == null ? null : Relative(Manifest);
    }

    private string Relative(string file)
    {
        string relative = Path.GetRelativePath(root, file);
        // Separate Windows volumes have no common relative path.
        return Path.IsPathRooted(relative) ? Path.GetFileName(file) : relative.Replace('\\', '/');
    }

    private static byte[] Bytes(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    private static string Text(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private Picture ReadPicture(string path)
    {
        var info = new FileInfo(path);
        long size = info.Length;
        DateTime time = info.LastWriteTimeUtc;
        if (pictures.TryGetValue(path, out var old) && old.Size == size && old.Time == time) return old;
        var bytes = Bytes(path);
        string hash = Digest(bytes);
        info.Refresh();
        if (info.Length != size || info.LastWriteTimeUtc != time)
            throw new IOException("Image changed during read.");
        if (old?.Hash == hash) return old with { Size = size, Time = time };
        try { return new(size, time, hash, PngImage.Read(new MemoryStream(bytes, writable: false)), null); }
        catch (InvalidDataException e) { return new(size, time, hash, null, e.Message); }
    }

    private static (long, DateTime) Stamp(FileInfo file)
    {
        try
        {
            file.Refresh();
            return (file.Length, file.LastWriteTimeUtc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (-1, default); }
    }

    private WatchRevision Read()
    {
        WatchRevision revision = new();
        // Cache exact spellings only for this scan, even when many sheets share one directory.
        var entries = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        try
        {
            // Model edits require a restart. Keep them out of the scene hash and the replay path.
            if (modelFiles.Length != 0 && !modelChanged)
            {
                var stamps = modelFiles.Select(Stamp).ToArray();
                initialModels ??= stamps;
                modelChanged = !stamps.SequenceEqual(initialModels);
            }
            revision.Files[SceneFile] = revision.Scene = Text(scene);
            revision.List = SceneList.Parse(revision.Scene, file =>
            {
                AssetPath.Resolve(directory, Path.GetFileName(scene), "Scene", "JSON", entries);
                string path = AssetPath.Resolve(directory, file, "Scene", "JSON", entries);
                string current = Relative(path);
                if (!revision.Files.TryGetValue(current, out var text))
                    revision.Files[current] = text = Text(path);
                return text;
            });
            if (revision.List != null)
                foreach (var (name, file) in SceneList.ParseManifest(revision.Scene)!.Files)
                    revision.Rooms[name] = Relative(Path.Combine(directory, file.Replace('\\', '/')));
            revision.Hash = revision.List?.Hash ?? SceneHash.Compute(Encoding.UTF8.GetBytes(revision.Scene));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            revision.Error = ex;
            // SceneList.Parse reports unreadable references at the list entry that named them.
            revision.ErrorFile = SceneFile;
        }

        if (Manifest != null)
        {
            Dictionary<string, Picture> found = new(StringComparer.Ordinal);
            string? failed = null;
            (PngImage, string) Load(string folder, string file)
            {
                string path = AssetPath.Resolve(folder, file, "Image", "PNG", entries);
                try
                {
                    if (!found.TryGetValue(path, out var picture))
                        found[path] = picture = ReadPicture(path);
                    revision.Files[Relative(path)] = picture.Hash;
                    return (picture.Pixels ?? throw new InvalidDataException(picture.Error), picture.Hash);
                }
                catch
                {
                    failed ??= Relative(path);
                    throw;
                }
            }

            try
            {
                string path = AssetPath.Resolve(root, Path.GetFileName(Manifest), "Image", "JSON", entries);
                byte[] bytes = Bytes(path);
                revision.Files[ImageFile!] = Digest(bytes);
                revision.Images = new ImageFiles { ReadPng = Load }.Read(path, bytes);
                pictures = found;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                revision.Error ??= ex;
                revision.ErrorFile ??= failed ?? ImageFile;
                // Keep valid decoded sheets when an editor briefly truncates the manifest.
                if (found.Count != 0) pictures = found;
            }
        }
        if (ParticleFile != null)
        {
            try
            {
                string path = AssetPath.Resolve(root, ParticleFile, "Particle", "JSON", entries);
                byte[] bytes = Bytes(path);
                revision.Files[ParticleFile] = Digest(bytes);
                revision.Particles = ParticleFiles.Parse(bytes, particleImages ? revision.Images : null);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                revision.Error ??= ex;
                revision.ErrorFile ??= ParticleFile;
            }
        }
        // Do the potentially long text comparisons here. Poll only observes completed reads.
        return previous != null && revision.Same(previous) ? previous : revision;
    }

    public WatchRevision Initial()
    {
        var initial = Read();
        if (initial.Error != null) throw initial.Error;
        return consumed = previous = initial;
    }

    // Reads are synchronous, potentially blocking IO. Never queue them behind the game's pool work.
    private Task<WatchRevision> Scan() =>
        Task.Factory.StartNew(Read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // At most one scan in flight. Between scans an idle frame does no work.
    public WatchRevision? Poll(long now)
    {
        if (read == null)
        {
            if (now < next) return null;
            read = Scan();
        }
        if (!read.IsCompleted) return null;
        var latest = read.GetAwaiter().GetResult();
        read = null;
        next = now + 125;
        var last = previous;
        previous = latest;
        if (last == null || !latest.Same(last) || consumed != null && latest.Same(consumed)) return null;
        return consumed = latest;
    }

    public void Confirm() => read = Scan();

    public bool? Confirmed(WatchRevision candidate)
    {
        if (!read!.IsCompleted) return null;
        var latest = read.GetAwaiter().GetResult();
        read = null;
        previous = latest;
        if (latest.Same(candidate)) return true;
        consumed = null;
        if (latest.Error is IOException or UnauthorizedAccessException)
            throw new IOException("Could not confirm the edited scene. Waiting for the file.");
        return false;
    }
}
