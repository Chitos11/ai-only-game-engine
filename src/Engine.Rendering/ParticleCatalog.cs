using System.Numerics;
using Engine.Core;

namespace Engine.Rendering;

public sealed class ParticleCatalog
{
    private readonly Dictionary<string, ParticleEffect> effects;
    internal ParticleCatalog(Dictionary<string, ParticleEffect> effects) => this.effects = effects;
    public IReadOnlyCollection<string> Names => effects.Keys;

    public ParticleEffect this[string name] => effects.TryGetValue(name, out var effect) ? effect
        : throw new ArgumentException($"Unknown particle '{name}'. Available: {string.Join(", ", AssetSuggestions.Closest(name, Names))}.");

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
