using System.Text.Json.Serialization;

namespace Engine.Rendering;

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

    /// <summary>Recycle by exact lifetimes in a fixed catalog. The catalog itself is never saved.</summary>
    public bool TryAdd(ParticleEmitter next, ParticleCatalog effects)
    {
        ArgumentNullException.ThrowIfNull(effects);
        ArgumentException.ThrowIfNullOrWhiteSpace(next.Name);
        _ = effects[next.Name];
        return Add(next, effects);
    }

    /// <summary>Reserve a fixed history after birth, independent of the editable effect file.</summary>
    public bool TryAddBurst(ParticleEmitter next, int retainTicks) =>
        Add(next.WithRetention(retainTicks, continuous: false), null);

    /// <summary>Keep the event until stopped, then retain its tail for the specified game ticks.</summary>
    public bool TryAddContinuous(ParticleEmitter next, int retainTicks) =>
        Add(next.WithRetention(retainTicks, continuous: true), null);

    private bool Add(ParticleEmitter next, ParticleCatalog? effects)
    {
        for (int index = 0; index < Count; index++)
        {
            var item = Items[index];
            // A new event's window must never shorten an earlier event's tail. A catalog-based
            // event cannot safely be reclaimed by an insertion that supplies no catalog.
            if (item.Retention is { } retention)
            {
                long? from = retention.Continuous ? item.StopTick : item.StartTick;
                if (from == null || next.StartTick - from.Value < retention.Ticks) continue;
            }
            else if (effects == null || !effects[item.Name!].Finished(item, next.StartTick)) continue;
            Items.RemoveAt(index);
            break;
        }
        if (Count == Capacity) return false;
        Items.Add(next);
        return true;
    }
}
