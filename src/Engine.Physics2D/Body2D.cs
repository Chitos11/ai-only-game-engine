using System.Numerics;
using nkast.Aether.Physics2D.Common;
using nkast.Aether.Physics2D.Dynamics;
using Vector2 = System.Numerics.Vector2;
using V = nkast.Aether.Physics2D.Common.Vector2;
using static Engine.Physics2D.Units;

namespace Engine.Physics2D;

public enum Motion { Static, Kinematic, Dynamic }

internal static class Units
{
    public static V ToPhysics(Vector2 v)
    {
        if (!float.IsFinite(v.X) || !float.IsFinite(v.Y)) throw new ArgumentOutOfRangeException(nameof(v));
        return new(v.X, v.Y);
    }

    public static Vector2 FromPhysics(V v) => new(v.X, v.Y);
    public static float Positive(float value) => value > 0 && float.IsFinite(value)
        ? value : throw new ArgumentOutOfRangeException(nameof(value));

    public static void Filter(int layer, int mask)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(layer);
        ArgumentOutOfRangeException.ThrowIfNegative(mask);
    }
}

public sealed class Collider2D
{
    internal int Order { get; }
    internal Fixture Fixture { get; }
    public Body2D Body { get; }
    public bool Sensor => Fixture.IsSensor;
    public int Layer => (int)Fixture.CollisionCategories;

    public float Friction
    {
        get => Fixture.Friction;
        set => Fixture.Friction = float.IsFinite(value) && value >= 0 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    public float Restitution
    {
        get => Fixture.Restitution;
        set => Fixture.Restitution = value is >= 0 and <= 1 ? value : throw new ArgumentOutOfRangeException(nameof(value));
    }

    internal Collider2D(Body2D body, Fixture fixture, int order, int layer, int mask, bool sensor)
    {
        (Body, Fixture, Order) = (body, fixture, order);
        fixture.Tag = this;
        fixture.IsSensor = sensor;
        fixture.CollisionCategories = (Category)layer;
        fixture.CollidesWith = (Category)mask;
    }
}

/// <summary>Lengths in metres, angles in radians. Local shape offsets rotate with the body.</summary>
public sealed class Body2D
{
    private readonly Body _body;
    internal PhysicsWorld2D? Owner { get; set; }
    internal Body Native => Owner != null ? _body : throw new InvalidOperationException("Body has been removed.");
    public string Id { get; }

    internal Body2D(PhysicsWorld2D owner, string id, Body body) => (Owner, Id, _body) = (owner, id, body);

    public bool FixedRotation { get => Native.FixedRotation; set => Native.FixedRotation = value; }
    public bool Bullet { get => Native.IsBullet; set => Native.IsBullet = value; }
    public bool Enabled { get => Native.Enabled; set => Native.Enabled = value; }
    public Vector2 Position { get => FromPhysics(Native.Position); set { Native.Position = ToPhysics(value); Native.Awake = true; } }
    public Vector2 Velocity { get => FromPhysics(Native.LinearVelocity); set => Native.LinearVelocity = ToPhysics(value); }
    public float Rotation
    {
        get => Native.Rotation;
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            Native.Rotation = value;
            Native.Awake = true;
        }
    }

    public void ApplyImpulse(Vector2 impulse) => Native.ApplyLinearImpulse(ToPhysics(impulse));
    public void ApplyForce(Vector2 force) => Native.ApplyForce(ToPhysics(force));

    private Collider2D Attach(Fixture f, int layer, int mask, bool sensor) =>
        new(this, f, Owner!.NextOrder++, layer, mask, sensor);

    public Collider2D Box(Vector2 size, int layer = 1, int mask = int.MaxValue, bool sensor = false,
        Vector2 offset = default, float density = 1)
    {
        Filter(layer, mask);
        return Attach(Native.CreateRectangle(Positive(size.X), Positive(size.Y), Positive(density), ToPhysics(offset)),
            layer, mask, sensor);
    }

    public Collider2D Circle(float radius, int layer = 1, int mask = int.MaxValue, bool sensor = false,
        Vector2 offset = default, float density = 1)
    {
        Filter(layer, mask);
        return Attach(Native.CreateCircle(Positive(radius), Positive(density), ToPhysics(offset)), layer, mask, sensor);
    }

    public Collider2D Edge(Vector2 start, Vector2 end, int layer = 1, int mask = int.MaxValue, bool sensor = false)
    {
        Filter(layer, mask);
        if (start == end) throw new ArgumentException("Edge requires two distinct endpoints.");
        return Attach(Native.CreateEdge(ToPhysics(start), ToPhysics(end)), layer, mask, sensor);
    }

    public Collider2D Polygon(ReadOnlySpan<Vector2> points, int layer = 1, int mask = int.MaxValue,
        bool sensor = false, float density = 1)
    {
        Filter(layer, mask);
        if (points.Length is < 3 or > 8) throw new ArgumentException("Supply 3 to 8 convex vertices.");
        var vertices = new Vertices(points.Length);
        foreach (var point in points) vertices.Add(ToPhysics(point));
        vertices.ForceCounterClockWise();
        var error = vertices.CheckPolygon();
        if (error != PolygonError.NoError) throw new ArgumentException($"Invalid convex polygon: {error}.");
        return Attach(Native.CreatePolygon(vertices, Positive(density)), layer, mask, sensor);
    }

    /// <summary>Compound upright capsule. Each cap and the centre box produce independent contact pairs.</summary>
    public Collider2D[] Capsule(float height, float radius, int layer = 1, int mask = int.MaxValue, bool sensor = false)
    {
        float half = Positive(height) / 2 - Positive(radius);
        if (half <= 0) throw new ArgumentException("Capsule height must exceed its diameter.");
        return [Box(new(radius * 2, half * 2), layer, mask, sensor),
            Circle(radius, layer, mask, sensor, new(0, -half)), Circle(radius, layer, mask, sensor, new(0, half))];
    }
}
