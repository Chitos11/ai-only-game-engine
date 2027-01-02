using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Engine.Core;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class ComponentRangeAttribute(double minimum, double maximum) : Attribute
{
    public double Minimum { get; } = minimum;
    public double Maximum { get; } = maximum;
}

/// <summary>Marks a string member as a scene-level asset name. Null selects no asset.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class AssetReferenceAttribute(string kind) : Attribute
{
    public string Kind { get; } = kind;
}

public sealed record ComponentDescription(string Name, int Version, JsonNode Schema);
public sealed record InspectedEntity(string Id, IReadOnlyDictionary<string, JsonElement> Components);
public sealed record UnregisteredComponent(string Entity, string Type);
public sealed record ComponentInspection(IReadOnlyList<InspectedEntity> Entities,
    IReadOnlyList<UnregisteredComponent> Unregistered)
{
    public IReadOnlyDictionary<string, JsonElement> Resources { get; init; } = new Dictionary<string, JsonElement>();
}

/// <summary>Components and resources share one namespace and one field-aware JSON contract per game.</summary>
public sealed partial class ComponentRegistry
{
    private sealed record Entry(Type Type, string Name, int Version, JsonNode Schema, bool Resource, bool RuntimeOnly,
        Action<World, Entity?, object> Install, SnapshotChecks Checks);

    private readonly Dictionary<Type, Entry> _components = [];
    private readonly Dictionary<Type, Entry> _resources = [];
    private readonly Dictionary<string, Entry> _names = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = CreateOptions();
    private static readonly JsonSerializerOptions SceneJson = CreateOptions(scene: true);

    public int Count => _names.Count;

    internal Type ResourceType(string name) =>
        _names.TryGetValue(name, out var entry) && entry.Resource ? entry.Type
            : throw new InvalidDataException($"Unknown resource '{name}' in CarryResources.");

    public void Register<T>(string name, int version = 1, bool runtimeOnly = false) where T : notnull =>
        Register(typeof(T), name, version, false, runtimeOnly, static (_, entity, value) => entity!.Add((T)value));

    public void RegisterResource<T>(string name, int version = 1, bool runtimeOnly = false) where T : notnull =>
        Register(typeof(T), name, version, true, runtimeOnly, static (world, _, value) => world.AddResource((T)value));

    private void Register(Type type, string name, int version, bool resource, bool runtimeOnly,
        Action<World, Entity?, object> install)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Regex.IsMatch(name, @"\A[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*\z"))
            throw new ArgumentException("Expected a lowercase namespace.name.", nameof(name));
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        var entries = resource ? _resources : _components;
        if (entries.ContainsKey(type))
            throw new ArgumentException($"Type '{type.Name}' already registered.");
        if (_names.ContainsKey(name))
            throw new ArgumentException($"Name '{name}' already registered.", nameof(name));
        Entry entry;
        try
        {
            var schema = Json.GetJsonSchemaAsNode(type, SchemaOptions);
            entry = new(type, name, version, schema, resource, runtimeOnly, install, GetSnapshotChecks(type, name));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new ArgumentException($"Cannot serialize '{name}': {ex.Message}", nameof(name), ex);
        }
        entries.Add(type, entry);
        _names.Add(name, entry);
    }

    public IEnumerable<ComponentDescription> Describe() => Describe(_components.Values);
    public IEnumerable<ComponentDescription> DescribeResources() => Describe(_resources.Values);

    private static IEnumerable<ComponentDescription> Describe(IEnumerable<Entry> entries) =>
        entries.OrderBy(e => e.Name, StringComparer.Ordinal)
            .Select(e => new ComponentDescription(e.Name, e.Version, e.Schema.DeepClone()));

    private static JsonElement Serialize(Entry entry, object value, string owner)
    {
        try { return JsonSerializer.SerializeToElement(value, entry.Type, Json); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidDataException($"Cannot serialize {owner} '{entry.Name}': {ex.Message}", ex);
        }
    }

    public ComponentInspection Inspect(World world, string? entityId = null, string? component = null)
    {
        if (component != null && (!_names.TryGetValue(component, out var match) || match.Resource))
            throw new KeyNotFoundException($"Unknown component '{component}'.");
        IReadOnlyList<Entity> selection = entityId == null ? world.Entities : [world.Find(entityId)];
        var entities = new List<InspectedEntity>();
        var unregistered = new List<UnregisteredComponent>();
        foreach (var entity in selection)
        {
            var values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (type, value) in world.Attached(entity))
            {
                if (!_components.TryGetValue(type, out var entry))
                {
                    if (component == null) unregistered.Add(new(entity.Id, type.Name));
                    continue;
                }
                if (component == null || entry.Name == component)
                    values.Add(entry.Name, Serialize(entry, value, $"entity '{entity.Id}' component"));
            }
            if (component == null || values.Count != 0) entities.Add(new(entity.Id, values));
        }
        if (component != null && entities.Count == 0)
            throw new KeyNotFoundException($"No matching entity has component '{component}'.");
        var resources = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (type, value) in world.Resources)
            if (_resources.TryGetValue(type, out var entry))
                resources.Add(entry.Name, Serialize(entry, value, "resource"));
        return new(entities, unregistered) { Resources = resources };
    }

    private static JsonSerializerOptions CreateOptions(bool scene = false, bool ordered = false)
    {
        var options = GameJson.CopyOptions();
        options.IncludeFields = true;
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            // Only scene input requires complete coordinates. Identify the BCL field contracts
            // without adding a geometry assembly dependency to Core.
            if (scene && info.Type.Assembly == typeof(float).Assembly &&
                info.Type.FullName is "System.Numerics.Vector2" or "System.Numerics.Vector3" or "System.Numerics.Vector4")
                foreach (var field in info.Properties) field.IsRequired = true;

            // Game attributes must not turn non-finite state into named JSON strings.
            if (info.NumberHandling != null) info.NumberHandling = JsonNumberHandling.Strict;
            // Keep get-only auto-properties (e.g. Radius), omit derived getters (e.g. Bounds).
            for (int i = info.Properties.Count - 1; i >= 0; i--)
            {
                var property = info.Properties[i];
                if (property.NumberHandling != null) property.NumberHandling = JsonNumberHandling.Strict;
                if (property.AttributeProvider is PropertyInfo { SetMethod: null, GetMethod: { } getter }
                    && !getter.IsDefined(typeof(CompilerGeneratedAttribute)))
                    info.Properties.RemoveAt(i);
            }
            if (ordered)
            {
                int order = 0;
                foreach (var property in info.Properties.OrderBy(p => p.Name, StringComparer.Ordinal))
                    property.Order = order++;
            }
        });
        options.TypeInfoResolver = resolver;
        options.MakeReadOnly();
        return options;
    }

    private static readonly JsonSchemaExporterOptions SchemaOptions = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = (context, node) =>
        {
            // Unsupported converters can export an unsatisfiable schema instead of throwing.
            if (node is JsonObject schema && schema["not"] is JsonValue negated &&
                negated.TryGetValue<bool>(out bool any) && any)
                throw new NotSupportedException($"Unsupported JSON type '{context.TypeInfo.Type.Name}'.");
            if (context.PropertyInfo?.AttributeProvider is MemberInfo member &&
                member.GetCustomAttribute<ComponentRangeAttribute>() is { } range)
            {
                node["minimum"] = range.Minimum;
                node["maximum"] = range.Maximum;
            }
            if (context.PropertyInfo?.AttributeProvider is MemberInfo field && field.IsDefined(typeof(SceneReferenceAttribute)))
            {
                if (context.PropertyInfo.PropertyType != typeof(string))
                    throw new InvalidOperationException("Mark string fields with SceneReference.");
                node["sceneReference"] = true;
            }
            if (context.PropertyInfo?.AttributeProvider is MemberInfo assetField &&
                assetField.GetCustomAttribute<AssetReferenceAttribute>() is { } asset)
            {
                if (context.PropertyInfo.PropertyType != typeof(string) || assetField.IsDefined(typeof(SceneReferenceAttribute)))
                    throw new InvalidOperationException("Use AssetReference on a single string without SceneReference.");
                if (asset.Kind is not ("image" or "region" or "clip" or "sound" or "music" or "particle" or "model"))
                    throw new InvalidOperationException("AssetReference expects image, region, clip, sound, music, particle or model.");
                node["assetReference"] = asset.Kind;
            }
            return node;
        }
    };
}
