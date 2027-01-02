using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>Names from one consistent set of manifests, including a proposed live edit.</summary>
internal sealed class AssetNames
{
    private readonly Dictionary<string, HashSet<string>> names = [];
    private readonly string scene;

    public AssetNames(string sceneFile, SpriteImages? images, SoundAssets? sounds, ParticleCatalog? particles = null,
        IReadOnlyCollection<string>? models = null)
    {
        scene = Path.GetFileNameWithoutExtension(sceneFile);
        if (images != null)
        {
            names["image"] = images.Entries.Select(x => x.Name).ToHashSet(StringComparer.Ordinal);
            names["region"] = images.Entries.SelectMany(x => x.Regions.Keys.Select(key => x.Name + "/" + key))
                .ToHashSet(StringComparer.Ordinal);
            names["clip"] = images.Entries.SelectMany(x => x.Clips.Keys.Select(key => x.Name + "/" + key))
                .ToHashSet(StringComparer.Ordinal);
        }
        if (models != null) names["model"] = models.ToHashSet(StringComparer.Ordinal);
        if (particles != null) names["particle"] = particles.Names.ToHashSet(StringComparer.Ordinal);
        if (sounds != null)
        {
            names["sound"] = sounds.Effects.Keys.ToHashSet(StringComparer.Ordinal);
            names["music"] = sounds.Music.Keys.ToHashSet(StringComparer.Ordinal);
        }
    }

    public void Check(IReadOnlyList<AssetUse> uses, SceneLoadException? prior = null)
    {
        if (uses.Count == 0) return;
        HashSet<(string?, string)> reported = [];
        int count = prior?.ErrorCount ?? 0;
        List<SceneError> errors = [.. prior?.Errors ?? []];
        foreach (var use in uses)
        {
            if (use.Kind == "scene") continue; // Core validates scene transitions.
            var allowed = names.GetValueOrDefault(use.Kind);
            if (allowed?.Contains(use.Name) == true || !reported.Add((use.Scene, use.Path))) continue;
            if (++count > 20) continue;
            string message = allowed == null ? $"Assets of kind '{use.Kind}' are not configured." :
                $"Unknown {use.Kind} '{use.Name}'.";
            errors.Add(new(use.Path, message, use.Entity, use.Component,
                allowed == null ? [] : ImageError.Suggestions(use.Name, allowed.Order(StringComparer.Ordinal)),
                use.Scene ?? scene) { Kind = use.Kind, AllowedCount = allowed?.Count ?? 0, Prefab = use.Prefab });
        }
        if (reported.Count > 0) throw new SceneLoadException(count, [.. errors]);
    }
}
