using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;

namespace Engine.ThreeD;

public sealed partial class CollisionSpace3D
{
    private readonly record struct Rule(uint Bit, uint Blocks, uint Touches);
    private sealed class Entry(CollisionTarget3D id, CollisionBody3D? body, CollisionShape tile) : IComparable<Entry>
    {
        public CollisionTarget3D Id { get; } = id;
        public CollisionBody3D? Body { get; } = body;
        public int CompareTo(Entry? other) => other == null ? 1 : Compare(Id, other.Id);
        public bool Enabled => Body?.Enabled ?? true;
        public string Layer => Body?.Layer ?? Id.Layer;
        public CollisionTarget3D Target => Id with { Layer = Layer };
        public CollisionShape Shape => Body == null ? tile : CollisionShape.Of(Body);
    }

    private readonly World world;
    private readonly CollisionHistory history;
    private readonly Dictionary<string, Rule> rules = new(StringComparer.Ordinal);
    private readonly List<string> tileLayers = [];
    private readonly Dictionary<string, Entry> bodies = new(StringComparer.Ordinal);
    private readonly List<Entity> pending = [];
    private readonly CollisionTree tree = new();
    private bool initialized;
    private int tileCount;
    private int registered;
    private List<TouchEvent3D> next = [];
    private readonly List<string> expired = [];

    /// <summary>Diagnostic counter for actual shape comparisons. Never saved.</summary>
    public long NarrowPhaseTests { get; private set; }
    /// <summary>Tree leaf insertions, including moves that change a bound. Never saved.</summary>
    public long GridInsertions => tree.Insertions;
    /// <summary>Number of tree node bounds tested, including rejected subtrees.</summary>
    public long BoundsTests => tree.Tests;
    public ReadOnlySpan<TouchEvent3D> Events => CollectionsMarshal.AsSpan(history.Events);

    private CollisionSpace3D(World world)
    {
        this.world = world;
        history = world.GetResource<CollisionHistory>();
        var layers = world.GetResource<CollisionLayers3D>().Layers;
        for (int i = 0; i < layers.Length; i++)
        {
            rules.Add(layers[i].Name, new(1u << i, 0, 0));
            if (layers[i].Tiles) tileLayers.Add(layers[i].Name);
        }
        foreach (var layer in layers)
        {
            uint blocks = 0, touches = 0;
            foreach (string name in layer.Blocks) blocks |= rules[name].Bit;
            foreach (string name in layer.Touches) touches |= rules[name].Bit;
            rules[layer.Name] = new(rules[layer.Name].Bit, blocks, touches);
        }
    }

    private Rule GetRule(string layer) => rules.TryGetValue(layer, out var rule) ? rule
        : throw new ArgumentException($"Unknown collision layer '{layer}'.");

    /// <summary>Supply one immutable group per tiles:true layer in declaration order, also after restore.</summary>
    public void RegisterTiles(string layer, ReadOnlySpan<Box3D> boxes)
    {
        if (registered == tileLayers.Count || tileLayers[registered] != layer)
            throw new InvalidOperationException("Register each tiles layer once in declaration order.");
        foreach (var box in boxes)
            Box(box.Size);
        foreach (var box in boxes)
        {
            tree.Add(new(new(layer, null, tileCount, tileCount), null, new(box.Center, box.Size, 0)));
            tileCount++;
        }
        registered++;
    }

    private void Sync()
    {
        if (registered < tileLayers.Count)
            throw new InvalidOperationException($"Call RegisterTiles for '{tileLayers[registered]}' after load or restore.");
        if (!initialized)
        {
            world.ComponentsChanged += pending.Add;
            initialized = true;
            foreach (var entity in world.Entities)
                if (entity.Has<CollisionBody3D>()) pending.Add(entity);
        }
        if (pending.Count == 0) return;
        foreach (var entity in pending)
        {
            string id = entity.Id;
            var body = entity.Has<CollisionBody3D>() ? entity.Get<CollisionBody3D>() : null;
            // Detached entities have no body. Order distinguishes a respawn with the same ID.
            if (bodies.TryGetValue(id, out var old))
            {
                if (old.Id.Order == entity.Order && ReferenceEquals(old.Body, body)) continue;
                tree.Remove(old);
                bodies.Remove(id);
            }
            if (body == null) continue;
            CheckBody(body, static (field, message) => throw new ArgumentException($"{field}: {message}"));
            GetRule(body.Layer);
            var entry = new Entry(new(body.Layer, id, entity.Order), body, default);
            bodies.Add(id, entry);
            tree.Add(entry);
        }
        pending.Clear();
    }

    private Entry Find(string id) => bodies.TryGetValue(id, out var entry) ? entry :
        throw new KeyNotFoundException($"No collision body for '{id}'.");

    public void Teleport(string id, Vector3 center)
    {
        if (!Finite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        Sync();
        var entry = Find(id);
        entry.Body!.Center = center;
        tree.Move(entry);
        history.Moves.Remove(id);
    }

    public CollisionMove3D? LastMove(string id)
    {
        Sync();
        var entry = Find(id);
        return history.Moves.TryGetValue(id, out var saved) && saved.Order == entry.Id.Order ? saved.Move : null;
    }

    /// <summary>Move this body only. Later movers see its updated position.</summary>
    public CollisionMove3D Move(string id, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        Sync();
        var entry = Find(id);
        var body = entry.Body!;
        var delta = body.Velocity * seconds;
        if (!Finite(body.Center + delta)) throw new InvalidOperationException("Invalid position or velocity.");
        var original = entry.Shape;
        uint blocks = GetRule(entry.Layer).Blocks;
        bool inside = false;
        var x = Sweep(0);
        var y = Sweep(1);
        var z = Sweep(2);
        body.Velocity = new(x == null ? body.Velocity.X : 0, y == null ? body.Velocity.Y : 0,
            z == null ? body.Velocity.Z : 0);
        tree.Move(entry);
        Contact3D blocked = (x == null ? Contact3D.None : delta.X > 0 ? Contact3D.Right : Contact3D.Left) |
                            (y == null ? Contact3D.None : delta.Y > 0 ? Contact3D.Up : Contact3D.Down) |
                            (z == null ? Contact3D.None : delta.Z > 0 ? Contact3D.Front : Contact3D.Back);
        CollisionMove3D result = new(blocked, x, y, z, inside);
        history.Moves[id] = new(entry.Id.Order, result);
        return result;

        bool Blocks(Entry wall) =>
            wall != entry && wall.Enabled && (blocks & GetRule(wall.Layer).Bit) != 0;

        // This margin belongs only to the current tangential sweep. Rebuild it
        // from touching faces so a restore or a teleport needs no cached support.
        FaceErrors Support(CollisionShape shape, int axis)
        {
            Vector3 lower = default, upper = default;
            foreach (var wall in tree.Find(shape))
            {
                if (!Blocks(wall) || wall.Shape.Radius != 0) continue;
                NarrowPhaseTests++;
                var slab = wall.Shape;
                for (int i = 0; i < 3; i++)
                {
                    if (i == axis || !shape.OnFace(slab, i)) continue;
                    float error = (float)CollisionShape.Roundoff(slab.Center[i], slab.Extent[i]);
                    if (shape.Center[i] < slab.Center[i]) upper[i] = Math.Max(upper[i], error);
                    else lower[i] = Math.Max(lower[i], error);
                }
            }
            return new(lower, upper);
        }

        // Crossing onto a thinner slab can leave the body inside it (or
        // hanging above it) by more than that slab's own precision. Align
        // now, even if the normal axis has already moved this tick.
        Vector3 Settle(CollisionShape shape, FaceErrors support, List<Entry> candidates)
        {
            Vector3 center = shape.Center;
            for (int i = 0; i < 3; i++)
            {
                if (support.Padding[i] == 0) continue;
                float? lower = null, upper = null;
                bool adjust = false;
                foreach (var wall in candidates)
                {
                    if (!Blocks(wall) || wall.Shape.Radius != 0) continue;
                    NarrowPhaseTests++;
                    var slab = wall.Shape;
                    bool positive = center[i] < slab.Center[i];
                    float margin = positive ? support.Upper[i] : support.Lower[i];
                    if (margin == 0 || !shape.OnFace(slab, i, margin)) continue;
                    float at = shape.FaceStop(slab, i, positive);
                    if (positive) upper = Math.Min(upper ?? at, at);
                    else lower = Math.Max(lower ?? at, at);
                    adjust |= !shape.OnFace(slab, i);
                }
                if (!adjust) continue;
                if (lower is float lo && upper is float hi)
                {
                    if (lo <= hi) center[i] = Math.Clamp(center[i], lo, hi);
                }
                else center[i] = lower ?? upper ?? center[i];
            }
            return center;
        }

        CollisionTarget3D? Sweep(int axis)
        {
            float amount = delta[axis];
            // The first sweep also reports overlaps for a stationary body.
            if (axis != 0 && amount == 0) return null;
            var shape = entry.Shape;
            var center = body.Center;
            float start = center[axis], end = start + amount;
            CollisionTarget3D? nearest = null;
            if (entry.Enabled && blocks != 0)
            {
                Vector3 path = default;
                path[axis] = amount;
                var support = amount == 0 ? default : Support(shape, axis);
                var candidates = tree.Find(shape, path, padding: support.Padding);
                foreach (var wall in candidates)
                {
                    if (!Blocks(wall)) continue;
                    NarrowPhaseTests++;
                    var obstacle = wall.Shape;
                    if (original.Intersects(obstacle)) { inside = true; continue; }
                    if (amount == 0 || !shape.Stop(obstacle, axis, amount > 0, end,
                        support.For(shape, obstacle), out float at)) continue;
                    if (nearest == null || at != end) nearest = wall.Target;
                    end = at;
                }
                if (support.Padding != default)
                {
                    center[axis] = end;
                    center = Settle(shape with { Center = center }, support, candidates);
                }
            }
            center[axis] = end;
            body.Center = center;
            return nearest;
        }
    }

    // Keep the two sides separate. A thick floor cannot increase the
    // allowance for a ceiling or for the curved surface of another sphere.
    private readonly record struct FaceErrors(Vector3 Lower, Vector3 Upper)
    {
        public Vector3 Padding => Vector3.Max(Lower, Upper);

        public Vector3 For(CollisionShape body, CollisionShape wall)
        {
            if (wall.Radius != 0) return default;
            Vector3 error = default;
            for (int i = 0; i < 3; i++)
            {
                float allowance = body.Center[i] < wall.Center[i] ? Upper[i] : Lower[i];
                if (allowance > 0 && body.NearPlane(wall, i, allowance)) error[i] = allowance;
            }
            return error;
        }
    }

    private bool Touching(Rule rule, CollisionShape shape, Entry b)
    {
        if (!b.Enabled) return false;
        var other = GetRule(b.Layer);
        if ((rule.Touches & other.Bit) == 0 && (other.Touches & rule.Bit) == 0) return false;
        NarrowPhaseTests++;
        return shape.Intersects(b.Shape, inclusive: true);
    }

    // The current geometry can differ from the last event stream, especially
    // at tick zero. Inspecting it must not consume the next enter or exit.
    internal void Inspect(string id, string? layer, List<CollisionTarget3D> contacts, List<CollisionTarget3D> overlaps)
    {
        Sync();
        if (layer != null) GetRule(layer);
        var body = Find(id);
        if (!body.Enabled) return;
        var rule = GetRule(body.Layer);
        var shape = body.Shape;
        foreach (var other in tree.Find(shape))
        {
            if (!Include(other, layer, id)) continue;
            if (Touching(rule, shape, other)) contacts.Add(other.Target);
            NarrowPhaseTests++;
            if (shape.Intersects(other.Shape)) overlaps.Add(other.Target);
        }
    }

    /// <summary>Compute contact transitions after movement, once per tick. Boundaries count as contact.</summary>
    public void StepContacts(long tick)
    {
        if (tick <= history.Tick) throw new InvalidOperationException("Compute contacts once per increasing tick.");
        Sync();
        var previous = history.Events;
        int old = 0;
        next.Clear();
        foreach (var a in tree.Entries)
        {
            if (!a.Enabled) continue;
            var rule = GetRule(a.Layer);
            var shape = a.Shape;
            foreach (var b in tree.Find(shape, after: a))
                if (Touching(rule, shape, b)) Merge(a.Target, b.Target);
        }
        while (old < previous.Count) End(previous[old++]);
        (history.Events, next) = (next, previous);
        history.Tick = tick;
        expired.Clear();
        foreach (var (id, saved) in history.Moves)
            if (!bodies.TryGetValue(id, out var entry) || entry.Id.Order != saved.Order) expired.Add(id);
        foreach (string id in expired) history.Moves.Remove(id);

        // Merge two streams ordered by tile registration then spawn order. Layer
        // changes terminate the old pair even if the new rules also permit it.
        void Merge(CollisionTarget3D a, CollisionTarget3D b)
        {
            while (old < previous.Count)
            {
                var prior = previous[old];
                if (prior.Phase == TouchPhase3D.Exit) { old++; continue; }
                int order = Compare(prior.A, a);
                if (order == 0) order = Compare(prior.B, b);
                if (order > 0) break;
                old++;
                if (order == 0 && prior.A == a && prior.B == b)
                {
                    next.Add(new(a, b, TouchPhase3D.Stay));
                    return;
                }
                End(prior);
            }
            next.Add(new(a, b, TouchPhase3D.Enter));
        }
        void End(TouchEvent3D prior)
        {
            if (prior.Phase != TouchPhase3D.Exit) next.Add(prior with { Phase = TouchPhase3D.Exit });
        }
    }

    private static int Compare(CollisionTarget3D a, CollisionTarget3D b) =>
        a.Tile.HasValue == b.Tile.HasValue ? a.Order.CompareTo(b.Order) : a.Tile.HasValue ? -1 : 1;
}
