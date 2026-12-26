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
        SnapshotEntity[] Entities, IReadOnlyDictionary<string, JsonElement> Resources,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Scene = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SceneStartTick = null);

    private static readonly JsonSerializerOptions SnapshotJson = GameJson.CopyOptions();

    private static readonly JsonSerializerOptions OrderedJson = CreateOptions(ordered: true);
    // Format 1 nests a component in entities[] / entity / components, and a resource in resources.
    private const int ComponentLimit = 64 - 4, ResourceLimit = 64 - 2;
    private sealed record SnapshotChecks(string? RestoreError, string? SaveError, bool CheckRuntimeTypes,
        JsonTypeInfo? Ordered = null);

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
        return new(restoreError, saveError, declared.Any(t => !t.IsSealed || t.IsArray),
            saveError == null && OrderedDepth(type, []) <= ComponentLimit ? OrderedJson.GetTypeInfo(type) : null);
    }

    // Only fixed member names and ordinary scalar encodings can bypass the JSON tree.
    // Dynamic keys, converters and recursive contracts need the original ordering and depth checks.
    private static int OrderedDepth(Type type, Dictionary<Type, int> depths)
    {
        const int fallback = ComponentLimit + 1;
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (depths.TryGetValue(type, out int depth)) return depth;
        if (type.IsDefined(typeof(JsonConverterAttribute))) return fallback;
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal)) return 0;
        // Memoize shared subgraphs and treat a back edge as unbounded.
        depths[type] = fallback;
        var info = Json.GetTypeInfo(type);
        if (info.Kind == JsonTypeInfoKind.Enumerable)
            return depths[type] = 1 + OrderedDepth(info.ElementType!, depths);
        if (info.Kind != JsonTypeInfoKind.Object || info.PolymorphismOptions != null ||
            info.OnSerializing != null || info.OnSerialized != null) return fallback;
        foreach (var property in info.Properties)
        {
            if (property.Get == null) continue;
            if (property.IsExtensionData || property.CustomConverter != null) return fallback;
            depth = Math.Max(depth, OrderedDepth(property.PropertyType, depths));
        }
        return depths[type] = depth + 1;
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

    internal byte[] Save(World world, long tick, string? scene = null, long sceneStartTick = 0)
    {
        var types = new Dictionary<string, int>(StringComparer.Ordinal);
        var errors = new List<string>();
        void Check(Dictionary<Type, Entry> entries, Type type, object value, string? id)
        {
            string Owner() => id == null ? "resource" : $"entity '{id}' component";
            if (!entries.TryGetValue(type, out var entry))
            {
                errors.Add($"Unregistered {Owner()} '{type.Name}'.");
                return;
            }
            if (entry.Checks.CheckRuntimeTypes)
            {
                try { CheckRuntimeType(type, value, "value"); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    errors.Add($"{Owner()} '{entry.Name}': {ex.Message}");
                    return;
                }
            }
            if (types.TryAdd(entry.Name, entry.Version) && entry.Checks.SaveError != null)
                errors.Add($"{Owner()}: {entry.Checks.SaveError}");
        }
        foreach (var entity in world.Entities)
            foreach (var (type, value) in world.Attached(entity))
                Check(_components, type, value, entity.Id);
        foreach (var (type, value) in world.Resources)
            Check(_resources, type, value, null);
        if (errors.Count != 0) throw new InvalidDataException(string.Join(" ", errors));

        var bytes = new ArrayBufferWriter<byte>(Math.Clamp(world.Entities.Count, 4, 8192) * 128);
        using var writer = new Utf8JsonWriter(bytes);
        using var values = new SnapshotValues();
        writer.WriteStartObject();
        writer.WriteStartArray("entities");
        foreach (var entity in world.Entities)
        {
            writer.WriteStartObject();
            writer.WriteStartObject("components");
            foreach (var (type, value) in world.Attached(entity))
                values.Add(_components[type], value, entity.Id);
            values.WriteTo(writer);
            writer.WriteEndObject();
            writer.WriteString("id", entity.Id);
            writer.WriteNumber("order", entity.Order);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteNumber("format", 1);
        writer.WriteNumber("nextOrder", world.NextOrder);
        writer.WriteStartObject("resources");
        foreach (var (type, value) in world.Resources)
            values.Add(_resources[type], value, null);
        values.WriteTo(writer);
        writer.WriteEndObject();
        if (scene != null)
        {
            writer.WriteString("scene", scene);
            writer.WriteNumber("sceneStartTick", sceneStartTick);
        }
        writer.WriteNumber("tick", tick);
        writer.WriteStartObject("types");
        foreach (var name in types.Keys.Order(StringComparer.Ordinal)) writer.WriteNumber(name, types[name]);
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.Flush();
        values.CheckDepth();
        return bytes.WrittenSpan.ToArray();
    }

    // Keep one entity's UTF-8 fragments. Serialize in attachment order (first failure wins),
    // then emit them in name order. All scratch state belongs to this save.
    private sealed class SnapshotValues : IDisposable
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        private readonly Utf8JsonWriter _writer;
        private readonly List<(string Name, int Start, int Length)> _parts = [];
        private Snapshot? _overflow;

        public SnapshotValues() => _writer = new(_buffer);
        public void Dispose() => _writer.Dispose();

        public void Add(Entry entry, object value, string? id)
        {
            int start = _buffer.WrittenCount;
            _writer.Reset(_buffer);
            if (entry.Checks.Ordered is { } info)
            {
                try { JsonSerializer.Serialize(_writer, value, info); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    string owner = id == null ? "resource" : $"entity '{id}' component";
                    // Sorting members can change which invalid field the serializer encounters first.
                    // Reproduce the original diagnostic on the failing value only.
                    Serialize(entry, value, owner);
                    throw new InvalidDataException($"Cannot serialize {owner} '{entry.Name}': {ex.Message}", ex);
                }
            }
            else
            {
                var data = Serialize(entry, value, id == null ? "resource" : $"entity '{id}' component");
                int depth = WriteOrdered(_writer, data);
                _writer.Flush();
                // The original envelope was serialized after *all* values. Defer its error
                // and let the same serializer supply the localized message and JSON path.
                if (_overflow == null && depth > (id == null ? ResourceLimit : ComponentLimit))
                {
                    var map = new Dictionary<string, JsonElement> { [entry.Name] = data };
                    _overflow = new(1, 0, 0, new Dictionary<string, int>(),
                        id == null ? [] : [new(id, 0, map)], id == null ? map : new Dictionary<string, JsonElement>());
                }
            }
            _parts.Add((entry.Name, start, _buffer.WrittenCount - start));
        }

        public void CheckDepth()
        {
            if (_overflow != null) JsonSerializer.SerializeToElement(_overflow, SnapshotJson);
        }

        public void WriteTo(Utf8JsonWriter writer)
        {
            _parts.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
            foreach (var part in _parts)
            {
                writer.WritePropertyName(part.Name);
                // The serializer or WriteOrdered just wrote exactly one complete value.
                writer.WriteRawValue(_buffer.WrittenSpan.Slice(part.Start, part.Length), skipInputValidation: true);
            }
            _parts.Clear();
            _buffer.ResetWrittenCount();
        }
    }

    // Sort object keys at every depth, including dictionaries inside components. Arrays keep their order.
    private static int WriteOrdered(Utf8JsonWriter writer, JsonElement value)
    {
        int depth = 0;
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    depth = Math.Max(depth, WriteOrdered(writer, property.Value));
                }
                writer.WriteEndObject();
                return depth + 1;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) depth = Math.Max(depth, WriteOrdered(writer, item));
                writer.WriteEndArray();
                return depth + 1;
            default:
                value.WriteTo(writer);
                return 0;
        }
    }

    internal (World World, long Tick, string? Scene, long SceneStartTick) Restore(ReadOnlySpan<byte> bytes,
        SceneList? scenes = null)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(bytes, SnapshotJson)
                ?? throw new InvalidDataException("Expected a snapshot document.");
            if (scenes == null ? snapshot.Scene != null || snapshot.SceneStartTick != null :
                snapshot.Scene == null || !scenes.Sources.ContainsKey(snapshot.Scene) ||
                snapshot.SceneStartTick is null or < 0 || snapshot.SceneStartTick > snapshot.Tick)
                throw new InvalidDataException("Invalid snapshot scene or sceneStartTick.");
            return (BuildWorld(snapshot), snapshot.Tick, snapshot.Scene, snapshot.SceneStartTick ?? 0);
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
