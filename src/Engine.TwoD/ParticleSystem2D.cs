using System.Numerics;

namespace Engine.TwoD;

public readonly record struct Particle2D(Vector2 Position, Vector2 Velocity, int LifeTicks,
    int Sprite = 0, uint Tint = 0xffffffff, float Scale = 1);

/// <summary>Fixed budget with no per-tick allocation. Render Live in emission order.</summary>
public sealed class ParticleSystem2D
{
    private readonly Particle2D[] _pool;
    private int _count;
    public ReadOnlySpan<Particle2D> Live => _pool.AsSpan(0, _count);
    public int Capacity => _pool.Length;

    public ParticleSystem2D(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _pool = new Particle2D[capacity];
    }

    public bool Emit(Particle2D particle)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(particle.LifeTicks);
        ArgumentOutOfRangeException.ThrowIfNegative(particle.Sprite);
        if (_count == Capacity) return false;
        _pool[_count++] = particle;
        return true;
    }

    public void Clear() => _count = 0;

    public void Step(float seconds, Vector2 acceleration = default)
    {
        if (!float.IsFinite(seconds) || seconds <= 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        int kept = 0;
        for (int i = 0; i < _count; i++)
        {
            var p = _pool[i];
            if (p.LifeTicks <= 1) continue;
            var velocity = p.Velocity + acceleration * seconds;
            _pool[kept++] = p with
            {
                Position = p.Position + velocity * seconds, Velocity = velocity, LifeTicks = p.LifeTicks - 1
            };
        }
        _count = kept;
    }
}
