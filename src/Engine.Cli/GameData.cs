using Engine.Rendering;

namespace Engine.Cli;

/// <summary>
/// Command-local paths. Previously generated hosts capture their original profile objects
/// in SDL factories and Windows delegates, so all of them need to see the same binding.
/// </summary>
internal sealed class GameData : IDisposable
{
    private static readonly AsyncLocal<GameData?> scope = new();
    private readonly GameData? parent = scope.Value;
    private readonly string directory;
    private readonly Dictionary<string, SpriteImages> loaded = new(StringComparer.Ordinal);

    public GameData(string path)
    {
        directory = Path.GetFullPath(path);
        if (!Directory.Exists(directory)) throw new ArgumentException("--data requires an existing directory.");
        scope.Value = this;
    }

    internal static GameData? Current => scope.Value;

    public static string Resolve(string file) =>
        scope.Value is { } data ? Path.Combine(data.directory, Path.GetFileName(file)) : file;

    public static SpriteImages Load(string manifest, Lazy<SpriteImages> original)
    {
        if (scope.Value is not { } data) return original.Value;
        if (!data.loaded.TryGetValue(manifest, out var images))
            data.loaded.Add(manifest, images = new ImageFiles().Read(manifest));
        return images;
    }

    public static void Install(string manifest, SpriteImages images) => scope.Value!.loaded[manifest] = images;

    private Dictionary<ParticleProfile, ParticleCatalog>? particles;

    public static ParticleCatalog Load(ParticleProfile profile, Lazy<ParticleCatalog> original)
    {
        if (scope.Value is not { } data) return original.Value;
        if (data.particles?.TryGetValue(profile, out var catalog) == true) return catalog;
        catalog = ParticleFiles.Read(profile.Manifest, profile.Images?.Load());
        Install(profile, catalog);
        return catalog;
    }

    public static void Install(ParticleProfile profile, ParticleCatalog catalog) =>
        (scope.Value!.particles ??= [])[profile] = catalog;

    public void Dispose() => scope.Value = parent;
}
