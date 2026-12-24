using System.Numerics;
using nkast.Aether.Physics2D.Collision;
using nkast.Aether.Physics2D.Collision.Shapes;
using nkast.Aether.Physics2D.Common;
using nkast.Aether.Physics2D.Dynamics;
using nkast.Aether.Physics2D.Dynamics.Joints;
using Vector2 = System.Numerics.Vector2;
using static Engine.Physics2D.Units;

namespace Engine.Physics2D;

public enum ContactPhase { Enter, Stay, Exit }

public readonly record struct ContactPair(Collider2D A, Collider2D B, Vector2 Normal, ContactPhase Phase)
{
    public bool Sensor => A.Sensor || B.Sensor;
    public Vector2 NormalFor(Collider2D collider) => collider == A ? -Normal : collider == B ? Normal :
        throw new ArgumentException("Collider is not part of the contact.");
}

public readonly record struct CastHit(Collider2D Collider, Vector2 Point, Vector2 Normal, float Fraction);

/// <summary>Single-threaded fixed step world. Read contacts after stepping, before the next step.</summary>
public sealed class PhysicsWorld2D(Vector2 gravity)
{
    private readonly World _world = new(ToPhysics(gravity));
    private readonly HashSet<string> _ids = [];
    private readonly List<ContactPair> _contacts = [];
    private Dictionary<(int, int), ContactPair> _previous = [], _current = [];
    internal int NextOrder;
    public IReadOnlyList<ContactPair> Contacts => _contacts;

    public Body2D Create(string id, Vector2 position, Motion motion = Motion.Static)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var p = ToPhysics(position);
        var type = motion switch
        {
            Motion.Static => BodyType.Static,
            Motion.Kinematic => BodyType.Kinematic,
            Motion.Dynamic => BodyType.Dynamic,
            _ => throw new ArgumentOutOfRangeException(nameof(motion))
        };
        if (!_ids.Add(id)) throw new ArgumentException($"Duplicate body ID '{id}'.");
        return new(this, id, _world.CreateBody(p, 0, type));
    }

    public void Remove(Body2D body)
    {
        if (body.Owner != this) throw new ArgumentException("Body does not belong to this world.");
        _world.Remove(body.Native);
        body.Owner = null;
        _ids.Remove(body.Id);
    }

    public void Hinge(Body2D a, Body2D b, Vector2 anchor)
    {
        if (a == b || a.Owner != this || b.Owner != this)
            throw new ArgumentException("Use distinct bodies in this world.");
        var pivot = ToPhysics(anchor);
        JointFactory.CreateRevoluteJoint(_world, a.Native, b.Native, pivot, pivot, true);
    }

    public void Step(float seconds)
    {
        _world.Step(Positive(seconds));
        _current.Clear();
        _contacts.Clear();
        foreach (var contact in _world.ContactList)
        {
            if (!contact.Enabled || !contact.IsTouching) continue;
            var a = (Collider2D)contact.FixtureA.Tag;
            var b = (Collider2D)contact.FixtureB.Tag;
            var normal = Vector2.Zero;
            if (!a.Sensor && !b.Sensor)
            {
                contact.GetWorldManifold(out var n, out _);
                normal = FromPhysics(n);
            }
            if (a.Order > b.Order)
            {
                (a, b) = (b, a);
                normal = -normal;
            }
            var key = (a.Order, b.Order);
            var pair = new ContactPair(a, b, normal, _previous.ContainsKey(key) ? ContactPhase.Stay : ContactPhase.Enter);
            _current.Add(key, pair);
            _contacts.Add(pair);
        }
        foreach (var (key, old) in _previous)
            if (!_current.ContainsKey(key)) _contacts.Add(old with { Phase = ContactPhase.Exit });
        (_previous, _current) = (_current, _previous);
        _contacts.Sort(static (x, y) => (x.A.Order, x.B.Order).CompareTo((y.A.Order, y.B.Order)));
    }

    private static bool Accept(Fixture f, int mask, bool includeSensors, Body2D? ignore) =>
        (includeSensors || !f.IsSensor) && ((int)f.CollisionCategories & mask) != 0 &&
        ((Collider2D)f.Tag).Body != ignore;

    public CastHit? Raycast(Vector2 from, Vector2 to, int mask = int.MaxValue, bool includeSensors = false,
        Body2D? ignore = null)
    {
        if (from == to) throw new ArgumentException("Ray length must be nonzero.");
        CastHit? hit = null;
        _world.RayCast((f, p, n, fraction) =>
        {
            if (!Accept(f, mask, includeSensors, ignore)) return -1;
            var collider = (Collider2D)f.Tag;
            if (Earlier(hit, collider, fraction)) hit = new(collider, FromPhysics(p), FromPhysics(n), fraction);
            return hit!.Value.Fraction;
        }, ToPhysics(from), ToPhysics(to));
        return hit;
    }

    private static bool Earlier(CastHit? hit, Collider2D collider, float fraction) =>
        hit is not { } last || fraction < last.Fraction || (fraction == last.Fraction && collider.Order < last.Collider.Order);

    private static PolygonShape Box(Vector2 size) =>
        new(PolygonTools.CreateRectangle(Positive(size.X) / 2, Positive(size.Y) / 2), 0);

    public IReadOnlyList<Collider2D> OverlapBox(Vector2 center, Vector2 size, int mask = int.MaxValue,
        bool includeSensors = false, Body2D? ignore = null) => Overlap(center, size / 2, Box(size), mask, includeSensors, ignore);

    public IReadOnlyList<Collider2D> OverlapCircle(Vector2 center, float radius, int mask = int.MaxValue,
        bool includeSensors = false, Body2D? ignore = null) =>
        Overlap(center, new(radius), new CircleShape(Positive(radius), 0), mask, includeSensors, ignore);

    private List<Collider2D> Overlap(Vector2 center, Vector2 half, Shape shape, int mask, bool sensors, Body2D? ignore)
    {
        var results = new List<Collider2D>();
        var transform = new Transform(ToPhysics(center), 0);
        _world.QueryAABB(f =>
        {
            if (!Accept(f, mask, sensors, ignore)) return true;
            var target = f.Body.GetTransform();
            if (Collision.TestOverlap(shape, 0, f.Shape, 0, ref transform, ref target))
                results.Add((Collider2D)f.Tag);
            return true;
        }, new AABB(ToPhysics(center - half), ToPhysics(center + half)));
        results.Sort(static (a, b) => a.Order.CompareTo(b.Order));
        return results;
    }

    public CastHit? BoxCast(Vector2 from, Vector2 to, Vector2 size, int mask = int.MaxValue,
        bool includeSensors = false, Body2D? ignore = null) =>
        SweepShape(from, to, size / 2, Box(size), mask, includeSensors, ignore);

    public CastHit? CircleCast(Vector2 from, Vector2 to, float radius, int mask = int.MaxValue,
        bool includeSensors = false, Body2D? ignore = null) =>
        SweepShape(from, to, new(radius), new CircleShape(Positive(radius), 0), mask, includeSensors, ignore);

    // Moving query vs stationary fixtures at the current tick. Use the broad phase before the TOI solver.
    private CastHit? SweepShape(Vector2 from, Vector2 to, Vector2 half, Shape shape, int mask, bool sensors, Body2D? ignore)
    {
        var a = new Transform(ToPhysics(from), 0);
        var input = new TOIInput
        {
            ProxyA = new DistanceProxy(shape, 0),
            SweepA = new Sweep { C0 = ToPhysics(from), C = ToPhysics(to) },
            TMax = 1
        };
        CastHit? hit = null;
        _world.QueryAABB(f =>
        {
            if (!Accept(f, mask, sensors, ignore)) return true;
            var collider = (Collider2D)f.Tag;
            var b = f.Body.GetTransform();
            if (Collision.TestOverlap(shape, 0, f.Shape, 0, ref a, ref b))
            {
                if (Earlier(hit, collider, 0)) hit = new(collider, from, Vector2.Zero, 0);
                return true;
            }
            input.ProxyB = new DistanceProxy(f.Shape, 0);
            input.SweepB = new Sweep { C0 = f.Body.Position, C = f.Body.Position, A0 = f.Body.Rotation, A = f.Body.Rotation };
            TimeOfImpact.CalculateTimeOfImpact(out var output, ref input);
            if (output.State != TOIOutputState.Touching || !Earlier(hit, collider, output.T)) return true;
            // Estimate the normal just before impact so the closest pair is still separated.
            var pos = Vector2.Lerp(from, to, Math.Max(0, output.T - .0001f));
            Distance.ComputeDistance(out var distance, out _, new DistanceInput
            {
                ProxyA = input.ProxyA, ProxyB = input.ProxyB,
                TransformA = new Transform(ToPhysics(pos), 0), TransformB = b
            });
            var normal = FromPhysics(distance.PointA - distance.PointB);
            if (normal.LengthSquared() > 0) normal = Vector2.Normalize(normal);
            hit = new(collider, FromPhysics(distance.PointB) + normal * f.Shape.Radius, normal, output.T);
            return true;
        }, new AABB(ToPhysics(Vector2.Min(from, to) - half), ToPhysics(Vector2.Max(from, to) + half)));
        return hit;
    }
}
