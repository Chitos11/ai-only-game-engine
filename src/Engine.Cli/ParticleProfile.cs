using Engine.Rendering;

namespace Engine.Cli;

/// <summary>Use the same profile in GameCli and in the drawing callback.</summary>
public sealed class ParticleProfile(string manifest, ImageProfile? images = null)
{
    private readonly Lazy<ParticleCatalog> original = new(() => ParticleFiles.Read(manifest, images?.Load()));
    internal string Manifest => GameData.Resolve(manifest);
    internal ImageProfile? Images => images;
    public ParticleCatalog Load() => GameData.Load(this, original);

    internal object Query(Dictionary<string, string> options)
    {
        if (!options.TryGetValue("--name", out string? name)) throw new ArgumentException("Use particles --name NAME.");
        var effect = Load()[name];
        var (x, y) = effect.Extents;
        return new
        {
            ok = true, name, effect.Count, intervalTicks = effect.Interval,
            durationTicks = effect.Interval == 0 ? (int?)effect.MaxLife : null,
            maxLifeTicks = effect.MaxLife, effect.Peak, bounds = new { left = -x, top = -y, right = x, bottom = y }
        };
    }

    internal static object Description => new
    {
        format = 1, effects = new { required = new[] { "count", "life" }, fields = ParticleFiles.Fields },
        curves = ParticleFiles.Curves, maxLive = ParticleEffect.Limit, units = "ticks, pixels, clockwise degrees, #RRGGBBAA"
    };
}
