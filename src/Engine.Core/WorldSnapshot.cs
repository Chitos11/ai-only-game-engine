using System.Buffers;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Engine.Core;

public sealed partial class ComponentRegistry
{
    private sealed record SnapshotEntity(string Id, long Order, IReadOnlyDictionary<string, JsonElement> Components);
    private sealed record Snapshot(int Format, long Tick, long NextOrder, IReadOnlyDictionary<string, int> Types,
        SnapshotEntity[] Entities, IReadOnlyDictionary<string, JsonElement> Resources);

    private static readonly JsonSerializerOptions SnapshotJson = GameJson.CopyOptions();

    // Use the serializer's selected constructor, including its actual member bindings for structs.
    // Inspection can still expose these types. Only snapshots require the reverse mapping.
    private static string? SnapshotContractError(Type type, string path, HashSet<Type> visited)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!visited.Add(type)) return null;
        if (type == typeof(Entity) || type == typeof(World))
            return $"{path} references {type.Name}. Store an entity ID instead.";
        if (type == typeof(object))
            return $"{path} needs a concrete type for restoration.";
        var info = Json.GetTypeInfo(type);
        if (info.KeyType is { } key && SnapshotContractError(key, path, visited) is { } keyError)
            return keyError;
        if (info.ElementType is { } element)
            return SnapshotContractError(element, path + "[]", visited);
        foreach (var property in info.Properties)
        {
            if (property.Get == null) continue;
            string member = $"{path}.{property.Name}";
            bool writable = property.Set != null && property.AttributeProvider is
                PropertyInfo { SetMethod.IsPublic: true } or FieldInfo { IsPublic: true, IsInitOnly: false };
            if (!writable && property.AssociatedParameter == null)
                return $"{member} has no public setter, writable field or matching constructor argument.";
            if (SnapshotContractError(property.PropertyType, member, visited) is { } error)
                return error;
        }
        return null;
    }

    internal byte[] Save(World world, long tick)
    {
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<string>();
        void Check(Dictionary<Type, Entry> entries, Type type, string owner)
        {
            if (!entries.TryGetValue(type, out var entry))
                errors.Add($"Unregistered {owner} '{type.Name}'.");
            else if (types.TryAdd(entry.Name, entry.Version) && entry.SnapshotError != null)
                errors.Add($"{owner}: {entry.SnapshotError}");
        }
        foreach (var entity in world.Entities)
            foreach (var (type, _) in world.Attached(entity))
                Check(_components, type, $"entity '{entity.Id}' component");
        foreach (var type in world.Resources.Keys)
            Check(_resources, type, "resource");
        if (errors.Count != 0) throw new InvalidDataException(string.Join(" ", errors));

        var state = Inspect(world);
        var entities = state.Entities.Select((e, i) =>
            new SnapshotEntity(e.Id, world.Entities[i].Order, e.Components)).ToArray();
        var snapshot = new Snapshot(1, tick, world.NextOrder, types, entities, state.Resources);
        var bytes = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(bytes))
            WriteOrdered(writer, JsonSerializer.SerializeToElement(snapshot, SnapshotJson));
        return bytes.WrittenSpan.ToArray();
    }

    // Sort object keys at every depth, including dictionaries inside components. Arrays keep their order.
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

    internal (World World, long Tick) Restore(ReadOnlySpan<byte> bytes)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(bytes, SnapshotJson)
                ?? throw new InvalidDataException("Expected a snapshot document.");
            return (BuildWorld(snapshot), snapshot.Tick);
        }
        catch (Exception ex) when (ex is not (InvalidDataException or OutOfMemoryException))
        {
            throw new InvalidDataException($"Invalid snapshot: {ex.Message}", ex);
        }
    }

    private World BuildWorld(Snapshot snapshot)
    {
        if (snapshot.Format != 1 || snapshot.Tick is < 0 or long.MaxValue ||
            snapshot.NextOrder is < 0 or long.MaxValue)
            throw new InvalidDataException("Invalid snapshot format, tick or nextOrder.");
        var world = new World();
        var used = new HashSet<string>(StringComparer.Ordinal);
        void Install(string name, JsonElement data, Entity? entity)
        {
            if (!_names.TryGetValue(name, out var entry) || entry.Resource != (entity == null))
                throw new InvalidDataException($"Unknown {(entity == null ? "resource" : "component")} '{name}'.");
            if (!snapshot.Types.TryGetValue(name, out int version) || version != entry.Version)
                throw new InvalidDataException($"Missing or incompatible version for '{name}'.");
            if (entry.SnapshotError != null) throw new InvalidDataException(entry.SnapshotError);
            used.Add(name);
            var value = data.Deserialize(entry.Type, Json);
            // Missing optional members and silently ignored input must not change the recovered state.
            if (value == null || !JsonElement.DeepEquals(data, Serialize(entry, value, entity?.Id ?? "resource")))
                throw new InvalidDataException($"Incomplete or invalid state for '{name}'.");
            entry.Install(world, entity, value);
        }

        foreach (var item in snapshot.Entities)
        {
            if (item == null || item.Order < world.NextOrder || item.Order >= snapshot.NextOrder)
                throw new InvalidDataException("Expected entities in strictly increasing spawn order below nextOrder.");
            world.NextOrder = item.Order;
            var entity = world.Spawn(item.Id);
            foreach (var (name, data) in item.Components) Install(name, data, entity);
        }
        world.NextOrder = snapshot.NextOrder;
        foreach (var (name, data) in snapshot.Resources) Install(name, data, null);
        if (used.Count != snapshot.Types.Count)
            throw new InvalidDataException("Snapshot contains unused type names.");
        return world;
    }
}
