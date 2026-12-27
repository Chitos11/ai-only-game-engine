using System.Numerics;
using Engine.Core;

namespace Engine.TwoD;

/// <summary>Exactly one of size (full box dimensions) and radius must be supplied.</summary>
public sealed class CollisionBody2D(Vector2 center, string layer, Vector2? size = null, float? radius = null)
{
    public Vector2 Center { get; internal set; } = center;
    public Vector2 Velocity { get; set; }
    public string Layer { get; set; } = layer;
    public Vector2? Size { get; } = size;
    public float? Radius { get; } = radius;
    public bool Enabled { get; set; } = true;
}

public sealed record CollisionLayer2D(string Name, string[] Blocks, string[] Touches, bool Tiles = false);
public sealed record CollisionLayers2D(CollisionLayer2D[] Layers);

/// <summary>Order disambiguates an old entity from a replacement with the same ID.</summary>
public readonly record struct CollisionTarget2D(string Layer, string? Entity, long Order, int? Tile = null);
public readonly record struct CollisionMove2D(Contact2D Blocked, CollisionTarget2D? Horizontal,
    CollisionTarget2D? Vertical, bool StartedOverlapping);
public readonly record struct CollisionHit2D(CollisionTarget2D Target, Vector2 Point, Vector2 Normal, float Fraction);
public enum TouchPhase2D { Enter, Stay, Exit }
public readonly record struct TouchEvent2D(CollisionTarget2D A, CollisionTarget2D B, TouchPhase2D Phase);

internal readonly record struct SavedMove(long Order, CollisionMove2D Move);
internal sealed class CollisionHistory
{
    public long Tick { get; set; } = -1;
    public List<TouchEvent2D> Events { get; set; } = [];
    public Dictionary<string, SavedMove> Moves { get; set; } = [];
}

/// <summary>Per-world collision index. Only the components, layer rules and history are snapshot state.</summary>
public sealed partial class CollisionSpace2D
{
    internal const string BodyName = "engine.collision";
    private const string RulesName = "engine.layers";
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<World, CollisionSpace2D> Spaces = new();

    public static void Register(ComponentRegistry registry)
    {
        registry.Register<CollisionBody2D>(BodyName);
        registry.RegisterResource<CollisionLayers2D>(RulesName);
        registry.RegisterResource<CollisionHistory>("engine.contacts", runtimeOnly: true);
        registry.AddSceneValidator(Validate);
    }

    /// <summary>Install the resources in a programmatically created world.</summary>
    public static CollisionSpace2D Create(World world, params CollisionLayer2D[] layers)
    {
        CheckRules(layers, static (field, message) => throw new ArgumentException($"{field}: {message}"));
        world.AddResource(new CollisionLayers2D(layers));
        world.AddResource(new CollisionHistory());
        return For(world);
    }

    public static CollisionSpace2D For(World world) => Spaces.GetValue(world, static w => new(w));

    private static void Validate(World world, SceneValidation errors)
    {
        HashSet<string>? names = null;
        if (world.HasResource<CollisionLayers2D>())
            names = CheckRules(world.GetResource<CollisionLayers2D>().Layers,
                (field, message) => errors.ResourceError(RulesName, message, field));
        else if (!errors.HasInputErrors)
            errors.ResourceError(RulesName, "Declare the collision layers.");
        foreach (var entity in world.Entities)
        {
            if (!entity.Has<CollisionBody2D>()) continue;
            var body = entity.Get<CollisionBody2D>();
            if (names != null && !names.Contains(body.Layer))
                errors.EntityError(entity.Id, BodyName, $"Unknown layer '{body.Layer}'.", "layer");
            CheckBody(body, (field, message) => errors.EntityError(entity.Id, BodyName, message, field));
        }
        world.AddResource(new CollisionHistory());
    }

    private static HashSet<string> CheckRules(CollisionLayer2D[] layers, Action<string, string> error)
    {
        HashSet<string> names = new(StringComparer.Ordinal);
        for (int i = 0; i < layers.Length; i++)
        {
            var name = layers[i].Name;
            string field = $"layers[{i}].name";
            if (i == 32) error(field, "At most 32 collision layers are supported.");
            if (string.IsNullOrWhiteSpace(name)) error(field, "Expected a non-empty layer name.");
            else if (!names.Add(name)) error(field, $"Duplicate layer '{name}'.");
        }
        for (int i = 0; i < layers.Length; i++)
        {
            Check(layers[i].Blocks, "blocks");
            Check(layers[i].Touches, "touches");

            void Check(string[] references, string field)
            {
                HashSet<string> seen = new(StringComparer.Ordinal);
                for (int j = 0; j < references.Length; j++)
                {
                    string name = references[j];
                    if (!names.Contains(name)) error($"layers[{i}].{field}[{j}]", $"Unknown layer '{name}'.");
                    else if (!seen.Add(name)) error($"layers[{i}].{field}[{j}]", $"Duplicate layer '{name}'.");
                }
            }
        }
        return names;
    }

    private static void CheckBody(CollisionBody2D body, Action<string?, string> error)
    {
        if (body.Size.HasValue == body.Radius.HasValue)
            error(body.Size.HasValue ? "radius" : null, "Specify either size or radius.");
        if (body.Size is { } size)
        {
            if (!Positive(size.X)) error("size.x", "Expected a positive, finite width.");
            if (!Positive(size.Y)) error("size.y", "Expected a positive, finite height.");
        }
        if (body.Radius is float radius && !Positive(radius)) error("radius", "Expected a positive, finite radius.");
        if (!Finite(body.Center)) error("center", "Expected a finite center.");
        if (!Finite(body.Velocity)) error("velocity", "Expected a finite velocity.");
    }

    private static bool Positive(float n) => n > 0 && float.IsFinite(n);
    private static bool Finite(Vector2 p) => float.IsFinite(p.X) && float.IsFinite(p.Y);
}
