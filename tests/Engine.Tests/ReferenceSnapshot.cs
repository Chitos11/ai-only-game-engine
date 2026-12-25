using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Engine.Core;

namespace Engine.Tests;

// Format 1 writer from 8092d48. On valid worlds reconstruct the used versions
// from inspection. Read spawn counters without adding public engine API.
internal sealed class ReferenceSnapshot
{
    private sealed record SnapshotEntity(string Id, long Order, IReadOnlyDictionary<string, JsonElement> Components);
    private sealed record Snapshot(int Format, long Tick, long NextOrder, IReadOnlyDictionary<string, int> Types,
        SnapshotEntity[] Entities, IReadOnlyDictionary<string, JsonElement> Resources);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Order")]
    private static extern long Order(Entity entity);
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_NextOrder")]
    private static extern long NextOrder(World world);
    private static readonly JsonSerializerOptions SnapshotJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly Dictionary<string, int> _versions;

    public ReferenceSnapshot(ComponentRegistry registry) =>
        _versions = registry.Describe().Concat(registry.DescribeResources()).ToDictionary(t => t.Name, t => t.Version);

    public byte[] Save<T>(Simulation<T> game)
    {
        var world = game.World;
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        var state = game.Components.Inspect(world);
        foreach (var entity in state.Entities)
            foreach (var name in entity.Components.Keys) types.TryAdd(name, _versions[name]);
        foreach (var name in state.Resources.Keys) types.TryAdd(name, _versions[name]);
        var entities = state.Entities.Select((e, i) =>
            new SnapshotEntity(e.Id, Order(world.Entities[i]), e.Components)).ToArray();
        var snapshot = new Snapshot(1, game.Tick, NextOrder(world), types, entities, state.Resources);
        var bytes = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(bytes))
            WriteOrdered(writer, JsonSerializer.SerializeToElement(snapshot, SnapshotJson));
        return bytes.WrittenSpan.ToArray();
    }

    private static void WriteOrdered(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteOrdered(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) WriteOrdered(writer, item);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
