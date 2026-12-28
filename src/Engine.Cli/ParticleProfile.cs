using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;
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

public sealed class ParticleCatalog
{
    private readonly Dictionary<string, ParticleEffect> effects;
    internal ParticleCatalog(Dictionary<string, ParticleEffect> effects) => this.effects = effects;
    public IReadOnlyCollection<string> Names => effects.Keys;

    public ParticleEffect this[string name] => effects.TryGetValue(name, out var effect) ? effect
        : throw new ArgumentException($"Unknown particle '{name}'. Available: {string.Join(", ", ImageError.Suggestions(name, Names))}.");

    /// <summary>Draw one event using a caller-owned scratch buffer shared between successive events.</summary>
    public void Draw(Frame2D frame, in ParticleEmitter emitter, GameClock clock, double fraction,
        int tickRate, Span<Particle> buffer, Vector2? center = null)
    {
        if (emitter.Name == null) return;
        var effect = this[emitter.Name];
        var time = clock.DrawTime(fraction);
        int count = effect.Sample(emitter, time.Tick, time.Fraction, buffer, center);
        effect.Record(frame, buffer[..count], tickRate);
    }
}

/// <summary>Bounded insertion order. A full list of live effects rejects the incoming event.</summary>
public sealed class ParticleList
{
    public int Capacity { get; }
    [JsonInclude] private List<ParticleEmitter> Items { get; }
    [JsonIgnore] public int Count => Items.Count;
    public ParticleEmitter this[int index] => Items[index];

    public ParticleList(int capacity) : this(capacity, []) { }

    [JsonConstructor]
    private ParticleList(int capacity, List<ParticleEmitter> items)
    {
        if (capacity is < 1 or > 4096) throw new ArgumentOutOfRangeException(nameof(capacity));
        ArgumentNullException.ThrowIfNull(items);
        if (items.Count > capacity || items.Any(item => item.Name == null))
            throw new ArgumentException("Invalid particle list.");
        Capacity = capacity;
        Items = items;
        Items.EnsureCapacity(capacity);
    }

    public void Stop(int index, long tick)
    {
        var item = Items[index];
        item.Stop(tick);
        Items[index] = item;
    }

    /// <summary>Use an immutable set of rules for lifetime-based recycling.</summary>
    public bool TryAdd(ParticleEmitter next, ParticleCatalog effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        return Add(next, effects, 0);
    }

    /// <summary>For editable trails, use a fixed retention window independent of the art.</summary>
    public bool TryAdd(ParticleEmitter next, int retainTicks)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(retainTicks);
        return Add(next, null, retainTicks);
    }

    private bool Add(ParticleEmitter next, ParticleCatalog? effects, int retainTicks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(next.Name);
        if (effects != null) _ = effects[next.Name];
        for (int index = 0; index < Count; index++)
        {
            var item = Items[index];
            bool expired = effects == null ? next.StartTick - item.StartTick >= retainTicks
                : effects[item.Name!].Finished(item, next.StartTick);
            if (!expired) continue;
            Items.RemoveAt(index);
            break;
        }
        if (Count == Capacity) return false;
        Items.Add(next);
        return true;
    }
}
