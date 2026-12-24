using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;

namespace Engine.Core;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class ComponentRangeAttribute(double minimum, double maximum) : Attribute
{
    public double Minimum { get; } = minimum;
    public double Maximum { get; } = maximum;
}

public sealed record ComponentDescription(string Name, int Version, JsonNode Schema);
public sealed record InspectedEntity(string Id, IReadOnlyDictionary<string, JsonElement> Components);
public sealed record UnregisteredComponent(string Entity, string Type);
public sealed record ComponentInspection(IReadOnlyList<InspectedEntity> Entities,
    IReadOnlyList<UnregisteredComponent> Unregistered);

/// <summary>Names and versions belong to one game. Only inspection uses the field-aware JSON contract.</summary>
public sealed class ComponentRegistry
{
    private readonly Dictionary<Type, (string Name, int Version)> _entries = [];
    private readonly HashSet<string> _names = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = CreateOptions();

    public int Count => _entries.Count;

    public void Register<T>(string name, int version = 1) where T : notnull
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!Regex.IsMatch(name, @"\A[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*\z"))
            throw new ArgumentException("Expected a lowercase namespace.name.", nameof(name));
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);
        if (_entries.ContainsKey(typeof(T)))
            throw new ArgumentException($"Component type '{typeof(T).Name}' already registered.");
        if (!_names.Add(name))
            throw new ArgumentException($"Component name '{name}' already registered.", nameof(name));
        _entries.Add(typeof(T), (name, version));
    }

    public IEnumerable<ComponentDescription> Describe() =>
        _entries.OrderBy(entry => entry.Value.Name, StringComparer.Ordinal)
            .Select(entry => new ComponentDescription(entry.Value.Name, entry.Value.Version,
                Json.GetJsonSchemaAsNode(entry.Key, SchemaOptions)));

    public ComponentInspection Inspect(World world, string? entityId = null, string? component = null)
    {
        if (component != null && !_names.Contains(component))
            throw new KeyNotFoundException($"Unknown component '{component}'.");
        IReadOnlyList<Entity> selection = entityId == null ? world.Entities : [world.Find(entityId)];
        var entities = new List<InspectedEntity>();
        var unregistered = new List<UnregisteredComponent>();
        foreach (var entity in selection)
        {
            var values = new SortedDictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var (type, value) in world.Attached(entity))
            {
                if (!_entries.TryGetValue(type, out var entry))
                {
                    if (component == null) unregistered.Add(new(entity.Id, type.Name));
                    continue;
                }
                if (component == null || entry.Name == component)
                    values.Add(entry.Name, JsonSerializer.SerializeToElement(value, type, Json));
            }
            if (component == null || values.Count != 0) entities.Add(new(entity.Id, values));
        }
        if (component != null && entities.Count == 0)
            throw new KeyNotFoundException($"No matching entity has component '{component}'.");
        return new(entities, unregistered);
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = GameJson.CopyOptions();
        options.IncludeFields = true;
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            // Keep get-only auto-properties (e.g. Radius), omit derived getters (e.g. Bounds).
            for (int i = info.Properties.Count - 1; i >= 0; i--)
            {
                if (info.Properties[i].AttributeProvider is PropertyInfo { SetMethod: null, GetMethod: { } getter }
                    && !getter.IsDefined(typeof(CompilerGeneratedAttribute)))
                    info.Properties.RemoveAt(i);
            }
        });
        options.TypeInfoResolver = resolver;
        return options;
    }

    private static readonly JsonSchemaExporterOptions SchemaOptions = new()
    {
        TreatNullObliviousAsNonNullable = true,
        TransformSchemaNode = (context, node) =>
        {
            if (context.PropertyInfo?.AttributeProvider is MemberInfo member &&
                member.GetCustomAttribute<ComponentRangeAttribute>() is { } range)
            {
                node["minimum"] = range.Minimum;
                node["maximum"] = range.Maximum;
            }
            return node;
        }
    };
}
