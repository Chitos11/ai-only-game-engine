using System.Numerics;
using System.Text.Json.Serialization;

namespace Engine.Rendering;

/// <summary>One saved event. StopTick excludes births on that tick. The default value is inactive.</summary>
public readonly record struct ParticleEmitter
{
    public string? Name { get; }
    public long StartTick { get; }
    public Vector2 Position { get; }
    public float Direction { get; }
    public uint Seed { get; }
    public long? StopTick { get; }

    [JsonConstructor]
    public ParticleEmitter(string? name, long startTick, Vector2 position, float direction, uint seed, long? stopTick = null)
    {
        if (name == null && startTick == 0 && position == default && direction == 0 && seed == 0 && stopTick == null)
            return;
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentOutOfRangeException.ThrowIfNegative(startTick);
        if (stopTick < startTick) throw new ArgumentOutOfRangeException(nameof(stopTick));
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y))
            throw new ArgumentOutOfRangeException(nameof(position));
        if (!float.IsFinite(direction)) throw new ArgumentOutOfRangeException(nameof(direction));
        (Name, StartTick, Position, Direction, Seed, StopTick) = (name, startTick, position, direction, seed, stopTick);
    }
}

public static class ParticleExtensions
{
    /// <summary>A writable field or local is required, as for TickTimer.</summary>
    public static void Stop(this ref ParticleEmitter emitter, long tick)
    {
        if (emitter.Name != null && emitter.StopTick == null)
            emitter = new(emitter.Name, emitter.StartTick, emitter.Position, emitter.Direction, emitter.Seed, tick);
    }
}
