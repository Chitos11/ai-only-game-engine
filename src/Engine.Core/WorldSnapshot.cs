using System.Buffers;
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Engine.Core;

public sealed partial class ComponentRegistry
{
    private sealed record SnapshotEntity(string Id, long Order, IReadOnlyDictionary<string, JsonElement> Components);
    private sealed record Snapshot(int Format, long Tick, long NextOrder, IReadOnlyDictionary<string, int> Types,
        SnapshotEntity[] Entities, IReadOnlyDictionary<string, JsonElement> Resources);

    private static readonly JsonSerializerOptions SnapshotJson = GameJson.CopyOptions();

    private sealed record SnapshotChecks(string? RestoreError, string? SaveError, bool CheckRuntimeTypes);

    private static SnapshotChecks GetSnapshotChecks(Type type, string name)
    {
        var declared = new HashSet<Type>();
        string? restoreError = SnapshotContractError(type, name, declared);
        // Keep format 1 readable. Newly detected omissions block only SaveSnapshot and StateHash.
        if (declared.FirstOrDefault(UnsupportedCollection) is { } collection)
            return new(restoreError, $"{name} cannot save collection '{collection}'.", false);
        string? saveError = restoreError;
        if (saveError == null)
        {
            foreach (var memberType in declared)
            {
                if (memberType.IsInterface || memberType.IsAbstract)
                    saveError = $"{name} needs a concrete type, found '{memberType}'.";
                else if (Json.GetTypeInfo(memberType) is { Kind: JsonTypeInfoKind.Object } info &&
                    UnsavedField(info) is { } field)
                    saveError = $"{name} does not serialize field '{field.DeclaringType!.Name}.{field.Name}'.";
                if (saveError != null) break;
            }
        }
        // Even sealed arrays can be covariant. Fully sealed value graphs need no extra walk.
        return new(restoreError, saveError, declared.Any(t => !t.IsSealed || t.IsArray));
    }

    private static bool UnsupportedCollection(Type type)
    {
        if (type == typeof(string) || type.IsSZArray) return false;
        // Memory<T> is a JSON collection without IEnumerable. Its byte variants use base64.
        if (type == typeof(Memory<byte>) || type == typeof(ReadOnlyMemory<byte>)) return true;
        if (!typeof(IEnumerable).IsAssignableFrom(type) && Json.GetTypeInfo(type).ElementType == null)
            return false;
        // Only exact types have known round-trip behavior. A subclass can hide extra fields.
        if (!type.IsGenericType) return true;
        var definition = type.GetGenericTypeDefinition();
        return definition != typeof(List<>) && definition != typeof(Queue<>) &&
            definition != typeof(Dictionary<,>) && definition != typeof(SortedDictionary<,>) &&
            definition != typeof(HashSet<>);
    }

    private static void CheckComparer(Type type, object value, string path)
    {
        if (!type.IsGenericType || type.GetProperty("Comparer") is not { } property) return;
        var family = type.GetGenericTypeDefinition() == typeof(SortedDictionary<,>)
            ? typeof(Comparer<>) : typeof(EqualityComparer<>);
        var expected = family.MakeGenericType(type.GenericTypeArguments[0]).GetProperty("Default")!.GetValue(null);
        if (!ReferenceEquals(property.GetValue(value), expected))
            throw new InvalidDataException($"{path} has a non-default comparer for '{type}'.");
    }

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

    // JSON metadata uses the property, not its compiler-generated storage. Match the CLR
    // declaration so that renamed properties and hidden members in base classes stay distinct.
    private static FieldInfo? UnsavedField(JsonTypeInfo info)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public |
            BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        static bool Ignored(MemberInfo member) =>
            member.GetCustomAttribute<JsonIgnoreAttribute>()?.Condition == JsonIgnoreCondition.Always;

        for (var type = info.Type; type != null; type = type.BaseType)
        {
            foreach (var field in type.GetFields(flags))
            {
                if (Ignored(field)) continue;
                MemberInfo member = field;
                if (field.IsDefined(typeof(CompilerGeneratedAttribute)) &&
                    field.Name.EndsWith(">k__BackingField", StringComparison.Ordinal) &&
                    type.GetProperty(field.Name[1..field.Name.IndexOf('>')], flags) is { } property)
                {
                    if (Ignored(property)) continue;
                    member = property;
                }
                if (!info.Properties.Any(p => p.Get != null && p.AttributeProvider is MemberInfo source &&
                    source.HasSameMetadataDefinitionAs(member))) return field;
            }
        }
        return null;
    }

    private static void CheckRuntimeType(Type declared, object? value, string path, int depth = 0)
    {
        if (value == null) return;
        declared = Nullable.GetUnderlyingType(declared) ?? declared;
        if (value.GetType() != declared)
            throw new InvalidDataException($"{path} declares '{declared}' but contains '{value.GetType()}'.");
        // Bound the preflight just like the JSON writer, including self-referential graphs.
        if (depth >= 64) throw new InvalidDataException($"{path} exceeds the snapshot depth limit.");
        var info = Json.GetTypeInfo(declared);
        if (info.ElementType is { } element)
        {
            CheckComparer(declared, value, path);
            IEnumerable items = value is IDictionary dictionary ? dictionary.Values : (IEnumerable)value;
            int index = 0;
            foreach (var item in items)
                CheckRuntimeType(element, item, $"{path}[{index++}]", depth + 1);
        }
        else
        {
            foreach (var member in info.Properties)
                if (member.Get != null)
                    CheckRuntimeType(member.PropertyType, member.Get(value), $"{path}.{member.Name}", depth + 1);
        }
    }

    internal byte[] Save(World world, long tick)
    {
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<string>();
        void Check(Dictionary<Type, Entry> entries, Type type, object value, string owner)
        {
            if (!entries.TryGetValue(type, out var entry))
            {
                errors.Add($"Unregistered {owner} '{type.Name}'.");
                return;
            }
            if (entry.Checks.CheckRuntimeTypes)
            {
                try { CheckRuntimeType(type, value, "value"); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    errors.Add($"{owner} '{entry.Name}': {ex.Message}");
                    return;
                }
            }
            if (types.TryAdd(entry.Name, entry.Version) && entry.Checks.SaveError != null)
                errors.Add($"{owner}: {entry.Checks.SaveError}");
        }
        foreach (var entity in world.Entities)
            foreach (var (type, value) in world.Attached(entity))
                Check(_components, type, value, $"entity '{entity.Id}' component");
        foreach (var (type, value) in world.Resources)
            Check(_resources, type, value, "resource");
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
            if (entry.Checks.RestoreError != null) throw new InvalidDataException(entry.Checks.RestoreError);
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
