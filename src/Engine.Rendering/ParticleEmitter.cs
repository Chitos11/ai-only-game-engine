using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Rendering;

/// <summary>A list slot's fixed lifetime policy, independent of art edits.</summary>
[method: JsonConstructor]
public readonly record struct ParticleRetention(int Ticks, bool Continuous);

/// <summary>One saved event. StopTick excludes births on that tick. The default value is inactive.</summary>
public readonly record struct ParticleEmitter
{
    [AssetReference("particle")]
    public string? Name { get; }
    public long StartTick { get; }
    [JsonIgnore] public Vector2 Position => SavedPosition.GetValueOrDefault();
    public float Direction { get; }
    public uint Seed { get; }
    public long? StopTick { get; }
    public ParticleRetention? Retention { get; }

    // The JSON schema exporter cannot represent an optional non-nullable Vector2 default.
    [JsonInclude, JsonPropertyName("position")] private Vector2? SavedPosition { get; }

    [JsonConstructor]
    private ParticleEmitter(string? name = null, long startTick = 0, Vector2? savedPosition = null,
        float direction = 0, uint seed = 0, long? stopTick = null, ParticleRetention? retention = null)
        : this(name, startTick, savedPosition.GetValueOrDefault(), direction, seed, stopTick, retention) { }

    public ParticleEmitter(string? name, long startTick, Vector2 position = default,
        float direction = 0, uint seed = 0, long? stopTick = null, ParticleRetention? retention = null)
    {
        if (name == null && startTick == 0 && position == default && direction == 0 && seed == 0 &&
            stopTick == null && retention == null)
            return;
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        if (retention is { Ticks: <= 0 }) throw new ArgumentOutOfRangeException(nameof(retention));
        if (stopTick < startTick) throw new ArgumentOutOfRangeException(nameof(stopTick));
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            throw new ArgumentOutOfRangeException(nameof(position));
        if (!float.IsFinite(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        (Name, StartTick, SavedPosition, Direction, Seed, StopTick, Retention) =
            (name, startTick, position, direction, seed, stopTick, retention);
    }

    internal ParticleEmitter WithRetention(int ticks, bool continuous) =>
        new(Name, StartTick, Position, Direction, Seed, StopTick, new(ticks, continuous));
}

public static class ParticleExtensions
{
    /// <summary>A writable field or local is required, as for TickTimer.</summary>
    public static void Stop(this ref ParticleEmitter emitter, long tick)
    {
        if (emitter.Name != null && emitter.StopTick == null)
            emitter = new(emitter.Name, emitter.StartTick, emitter.Position, emitter.Direction, emitter.Seed, tick, emitter.Retention);
    }
}
