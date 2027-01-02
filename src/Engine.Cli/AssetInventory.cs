using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed record FontEntry(string Name, string File, bool Bold = false, int? Fallback = null);
internal sealed record FontManifest(FontEntry[] Fonts);

/// <summary>Read-only inspection. Bad files retain their raw metadata when it is readable.</summary>
internal sealed class AssetInventory(string defaultScene)
{
    private readonly string fontDirectory = DirectoryOf(defaultScene);
    private readonly Dictionary<string, (long Bytes, string Hash)> files = new(StringComparer.Ordinal);
    public List<AssetRow> Rows { get; } = [];
    public List<AssetUse> Uses { get; } = [];

    private static string DirectoryOf(string file) => Path.GetDirectoryName(Path.GetFullPath(file))!;

    public void Read<TGame, TInput>(GameCli<TGame, TInput> cli, string scene, string? start, long seed, bool unused)
        where TGame : Simulation<TInput> where TInput : struct
    {
        if (cli.Images != null)
        {
            string manifest = cli.Images.Manifest;
            new ImageFiles { Inspect = sheet =>
            {
                var row = Describe("image", sheet.Name, DirectoryOf(manifest), sheet.File, sheet.Error);
                Rows.Add(row);
                foreach (string name in sheet.Regions) Rows.Add(row with { Kind = "region", Name = sheet.Name + "/" + name });
                foreach (string name in sheet.Clips) Rows.Add(row with { Kind = "clip", Name = sheet.Name + "/" + name });
            } }.Read(manifest);
        }

        if (cli.Models is { } models)
        {
            string directory = DirectoryOf(models.Manifest);
            models.Inspect((name, file, error) => Rows.Add(Describe("model", name, directory, file, error)));
        }

        if (cli.Particles != null)
        {
            string manifest = cli.Particles.Manifest;
            foreach (string name in cli.Particles.Load().Names)
                Rows.Add(Describe("particle", name, DirectoryOf(manifest), Path.GetFileName(manifest)));
        }

        if (cli.Sounds != null)
        {
            string manifest = cli.Sounds.Manifest;
            SoundFiles.Load(manifest, cli.Sounds.Names, (kind, name, file, error) =>
                Rows.Add(Describe(kind, name, DirectoryOf(manifest), file, error)));
        }
        if (cli.Ui?.Languages is { } languages)
        {
            string root = DirectoryOf(GameData.Resolve(cli.Ui.File));
            foreach (var (code, file) in languages.Entries(root)) Rows.Add(Describe("language", code, root, file));
        }
        ReadFonts();
        ReadScenes(cli, scene, start, seed);
        if (unused) ScanData(cli.Models != null);
    }

    private static bool Unreadable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException
        or NotSupportedException or ArgumentException or JsonException;

    private AssetRow Describe(string kind, string name, string directory, string? relative,
        string? error = null, Action<string>? check = null)
    {
        string? file = relative?.Replace('\\', '/');
        if (file == null || file.StartsWith('/') || file.Contains(':') || file.Split('/').Contains(".."))
            return new(kind, name, null, null, null, Error: "Expected a relative file inside the manifest directory.");
        long? bytes = null;
        string? hash = null, sceneHash = null;
        try
        {
            string full = AssetPath.Resolve(directory, file, "Asset", "File");
            if (!files.TryGetValue(full, out var stamp))
            {
                using var input = File.OpenRead(full);
                stamp = (input.Length, Convert.ToHexStringLower(SHA256.HashData(input)));
                files.Add(full, stamp);
            }
            (bytes, hash) = stamp;
            if (kind == "scene") sceneHash = SceneHash.FromFile(full);
            check?.Invoke(full);
        }
        catch (SceneLoadException ex)
        {
            Collect(name, ex.AssetReferences);
            error = $"Invalid scene at {ex.Errors[0].Path}.";
        }
        catch (Exception ex) when (Unreadable(ex))
        {
            error ??= hash == null ? "Missing or unreadable file." : $"Invalid {kind} file.";
        }
        return new(kind, name, file, bytes, hash, SceneHash: sceneHash, Error: error);
    }

    private void Collect(string scene, IReadOnlyList<AssetUse> references)
    {
        foreach (var use in references) Uses.Add(use with { Scene = scene });
    }

    private void ReadScenes<TGame, TInput>(GameCli<TGame, TInput> cli, string path, string? start, long seed)
        where TGame : Simulation<TInput> where TInput : struct
    {
        string directory = DirectoryOf(path);
        SceneList.Manifest? list = null;
        if (cli.LoadSceneText != null)
        {
            try
            {
                var full = AssetPath.Resolve(directory, Path.GetFileName(path), "Scene", "JSON");
                list = SceneList.ParseManifest(File.ReadAllText(full));
            }
            catch (Exception e) when (Unreadable(e)) { throw new InvalidDataException("Cannot read scene document."); }
        }
        if (list == null)
        {
            if (start != null) throw new ArgumentException("--start-scene requires a scene list.");
            var name = Path.GetFileNameWithoutExtension(path);
            Rows.Add(Describe("scene", name, directory, Path.GetFileName(path), check: full =>
            {
                var game = cli.LoadWithSeed == null ? cli.Load(full) : cli.LoadWithSeed(full, seed);
                Collect(name, game.AssetReferences);
            }));
            return;
        }

        if (start != null && !list.Files.ContainsKey(start)) throw new ArgumentException("Unknown --start-scene.");
        Uses.Add(new("scene", start ?? list.Start, start == null ? "$.start" : "--start-scene", null, null, null));
        foreach (var (name, file) in list.Files.OrderBy(p => p.Key, StringComparer.Ordinal))
            Rows.Add(Describe("scene", name, directory, file, check: full =>
                Collect(name, cli.LoadSceneText!(File.ReadAllText(full), seed).AssetReferences)));
    }

    private void ReadFonts()
    {
        if (!File.Exists(Path.Combine(fontDirectory, "fonts.json"))) return;
        FontManifest manifest;
        try { manifest = GameJson.Read<FontManifest>(AssetPath.Resolve(fontDirectory, "fonts.json", "Font", "JSON")); }
        catch (Exception e) when (Unreadable(e)) { throw new InvalidDataException("Cannot read font manifest."); }
        string root = Path.GetDirectoryName(fontDirectory) ?? fontDirectory;
        foreach (var item in manifest.Fonts)
        {
            if (item == null) throw new InvalidDataException("Expected a font entry.");
            Rows.Add(Describe("font", item.Name, root, item.File, check: CheckFont));
        }
    }

    // Inspect the sfnt directory without opening SDL or depending on installed system fonts.
    private static void CheckFont(string file)
    {
        using var input = File.OpenRead(file);
        Span<byte> bytes = stackalloc byte[16];
        input.ReadExactly(bytes[..12]);
        uint magic = BinaryPrimitives.ReadUInt32BigEndian(bytes);
        int tables = BinaryPrimitives.ReadUInt16BigEndian(bytes[4..]);
        if (magic is not (0x00010000 or 0x4F54544F or 0x74727565) || tables == 0)
            throw new InvalidDataException();
        for (int i = 0; i < tables; i++)
        {
            input.ReadExactly(bytes);
            long offset = BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]);
            if (offset + BinaryPrimitives.ReadUInt32BigEndian(bytes[12..]) > input.Length)
                throw new InvalidDataException();
        }
    }

    private void ScanData(bool models)
    {
        string data = DirectoryOf(GameData.Resolve(defaultScene));
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string full in Directory.EnumerateFiles(data, "*", options))
        {
            if (files.ContainsKey(full)) continue;
            string? kind = Path.GetExtension(full).ToLowerInvariant() switch
            {
                ".png" => "image", ".wav" => "sound", ".ogg" => "music",
                ".glb" or ".gltf" when models => "model", _ => null
            };
            if (kind == null) continue;
            string file = Path.GetRelativePath(data, full).Replace('\\', '/');
            Rows.Add(Describe(kind, file, data, file, check: path =>
            {
                if (kind == "image")
                {
                    using var input = File.OpenRead(path);
                    PngImage.Read(input);
                }
                else if (kind != "model") AudioFile.Open(path, kind == "music");
            }) with { Listed = false });
        }
    }
}
