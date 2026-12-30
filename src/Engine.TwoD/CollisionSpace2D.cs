using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;

namespace Engine.TwoD;

public sealed partial class CollisionSpace2D
{
    private readonly record struct Rule(uint Bit, uint Blocks, uint Touches);
    private sealed class Entry(CollisionTarget2D id, CollisionBody2D? body, CollisionShape tile) : IComparable<Entry>
    {
        public CollisionTarget2D Id { get; } = id;
        public CollisionBody2D? Body { get; } = body;
        public int CompareTo(Entry? other) => other == null ? 1 : Compare(Id, other.Id);
        public bool Enabled => Body?.Enabled ?? true;
        public string Layer => Body?.Layer ?? Id.Layer;
        public CollisionTarget2D Target => Id with { Layer = Layer };
        public CollisionShape Shape => Body == null ? tile : CollisionShape.Of(Body);
    }

    private readonly World world;
    private readonly CollisionHistory history;
    private readonly Dictionary<string, Rule> rules = new(StringComparer.Ordinal);
    private readonly List<string> tileLayers = [];
    private readonly Dictionary<string, Entry> bodies = new(StringComparer.Ordinal);
    private readonly List<Entity> pending = [];
    private readonly CollisionGrid grid = new();
    private bool initialized;
    private volatile bool synced;
    private long narrowPhaseTests;
    private int tileCount;
    private int registered;
    private List<TouchEvent2D> next = [];
    private readonly List<string> expired = [];

    /// <summary>Diagnostic counter for actual shape comparisons. Never saved.</summary>
    public long NarrowPhaseTests => Volatile.Read(ref narrowPhaseTests);
    /// <summary>Number of grid insertions, including moves to another cell. Never saved.</summary>
    public long GridInsertions => grid.Insertions;
    public ReadOnlySpan<TouchEvent2D> Events => CollectionsMarshal.AsSpan(history.Events);

    private CollisionSpace2D(World world)
    {
        this.world = world;
        history = world.GetResource<CollisionHistory>();
        var layers = world.GetResource<CollisionLayers2D>().Layers;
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
    public void RegisterTiles(string layer, ReadOnlySpan<Rect2D> rectangles)
    {
        if (registered == tileLayers.Count || tileLayers[registered] != layer)
            throw new InvalidOperationException("Register each tiles layer once in declaration order.");
        foreach (var r in rectangles)
            if (!Positive(r.Width) || !Positive(r.Height) || !float.IsFinite(r.X) || !float.IsFinite(r.Y) ||
                !float.IsFinite(r.Right) || !float.IsFinite(r.Bottom))
                throw new ArgumentException("Expected finite, positive tile rectangles.");
        foreach (var r in rectangles)
        {
            grid.Add(new(new(layer, null, tileCount, tileCount), null, new(r, 0)));
            tileCount++;
        }
        registered++;
    }

    // World changes are single-writer. The first reader publishes all pending
    // changes to the others before they can touch the index.
    private void Sync()
    {
        if (synced) return;
        lock (pending)
        {
            if (synced) return;
            ApplyPending();
            synced = true;
        }
    }

    private void Invalidate(Entity entity)
    {
        pending.Add(entity);
        synced = false;
    }

    private void ApplyPending()
    {
        if (registered < tileLayers.Count)
            throw new InvalidOperationException($"Call RegisterTiles for '{tileLayers[registered]}' after load or restore.");
        if (!initialized)
        {
            world.ComponentsChanged += Invalidate;
            initialized = true;
            foreach (var entity in world.Entities)
                if (entity.Has<CollisionBody2D>()) pending.Add(entity);
        }
        if (pending.Count == 0) return;
        foreach (var entity in pending)
        {
            string id = entity.Id;
            var body = entity.Has<CollisionBody2D>() ? entity.Get<CollisionBody2D>() : null;
            // Detached entities have no body. Order distinguishes a respawn with the same ID.
            if (bodies.TryGetValue(id, out var old))
            {
                if (old.Id.Order == entity.Order && ReferenceEquals(old.Body, body)) continue;
                grid.Remove(old);
                bodies.Remove(id);
            }
            if (body == null) continue;
            CheckBody(body, static (field, message) => throw new ArgumentException($"{field}: {message}"));
            GetRule(body.Layer);
            var entry = new Entry(new(body.Layer, id, entity.Order), body, default);
            bodies.Add(id, entry);
            grid.Add(entry);
        }
        pending.Clear();
    }

    private Entry Find(string id) => bodies.TryGetValue(id, out var entry) ? entry :
        throw new KeyNotFoundException($"No collision body for '{id}'.");

    public void Teleport(string id, Vector2 center)
    {
        if (!Finite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        Sync();
        var entry = Find(id);
        var before = entry.Shape;
        entry.Body!.Center = center;
        grid.Move(entry, before);
        history.Moves.Remove(id);
    }

    public CollisionMove2D? LastMove(string id)
    {
        Sync();
        var entry = Find(id);
        return history.Moves.TryGetValue(id, out var saved) && saved.Order == entry.Id.Order ? saved.Move : null;
    }

    /// <summary>Move this body only. Later movers see its updated position.</summary>
    public CollisionMove2D Move(string id, float seconds)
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
        var x = Sweep(true, delta.X);
        var y = Sweep(false, delta.Y);
        body.Velocity = new(x == null ? body.Velocity.X : 0, y == null ? body.Velocity.Y : 0);
        grid.Move(entry, original);
        Contact2D blocked = (x == null ? Contact2D.None : delta.X > 0 ? Contact2D.Right : Contact2D.Left) |
                            (y == null ? Contact2D.None : delta.Y > 0 ? Contact2D.Down : Contact2D.Up);
        CollisionMove2D result = new(blocked, x, y, inside);
        history.Moves[id] = new(entry.Id.Order, result);
        return result;

        bool Blocks(Entry wall) => wall != entry && wall.Enabled && (blocks & GetRule(wall.Layer).Bit) != 0;

        CollisionTarget2D? Sweep(bool horizontal, float amount)
        {
            if (!horizontal && amount == 0) return null;
            var shape = entry.Shape;
            float start = horizontal ? body.Center.X : body.Center.Y;
            float end = start + amount;
            CollisionTarget2D? nearest = null;
            if (entry.Enabled && blocks != 0)
            {
                var path = horizontal ? new Vector2(amount, 0) : new Vector2(0, amount);
                var candidates = grid.FindSegment(shape, path);
                bool? lower = null, upper = null;
                foreach (var wall in candidates)
                {
                    if (!Blocks(wall)) continue;
                    narrowPhaseTests++;
                    var obstacle = wall.Shape;
                    if (original.Intersects(obstacle)) { inside = true; continue; }
                    if (amount == 0 || !shape.Stop(obstacle, start, end, horizontal, amount > 0, out float at, out bool lip))
                        continue;
                    if (lip && SlidesAlong(obstacle)) continue;
                    if (nearest == null || at != end) nearest = wall.Target;
                    end = at;
                }

                // Crossing a join under gravity is still a slide if the
                // circle projects onto a flat face on the same side.
                bool SlidesAlong(CollisionShape obstacle)
                {
                    if ((horizontal ? delta.Y : delta.X) == 0) return true;
                    if (PositiveSide(obstacle)) return upper ??= OnFace(true);
                    return lower ??= OnFace(false);
                }

                bool PositiveSide(CollisionShape wall) => horizontal
                    ? wall.Top > body.Center.Y : wall.Left > body.Center.X;

                bool OnFace(bool positive)
                {
                    foreach (var tile in candidates)
                    {
                        if (!Blocks(tile)) continue;
                        var face = tile.Shape;
                        if (PositiveSide(face) != positive) continue;
                        narrowPhaseTests++;
                        if (shape.OnFlatFace(face, horizontal)) return true;
                    }
                    return false;
                }
            }
            body.Center = horizontal ? new(end, body.Center.Y) : new(body.Center.X, end);
            return nearest;
        }
    }

    private bool Touching(Rule rule, CollisionShape shape, Entry b)
    {
        if (!b.Enabled) return false;
        var other = GetRule(b.Layer);
        if ((rule.Touches & other.Bit) == 0 && (other.Touches & rule.Bit) == 0) return false;
        narrowPhaseTests++;
        return shape.Intersects(b.Shape, inclusive: true);
    }

    // The current geometry can differ from the last event stream, especially
    // at tick zero. Inspecting it must not consume the next enter or exit.
    internal void Inspect(string id, string? layer, List<CollisionTarget2D> contacts, List<CollisionTarget2D> overlaps)
    {
        Sync();
        if (layer != null) GetRule(layer);
        var body = Find(id);
        if (!body.Enabled) return;
        var rule = GetRule(body.Layer);
        var shape = body.Shape;
        foreach (var other in grid.FindArea(shape, layer: layer))
        {
            if (!Include(other, id)) continue;
            if (Touching(rule, shape, other)) contacts.Add(other.Target);
            narrowPhaseTests++;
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
        foreach (var a in grid.Entries)
        {
            if (!a.Enabled) continue;
            var rule = GetRule(a.Layer);
            var shape = a.Shape;
            foreach (var b in grid.FindArea(shape, after: a))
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
        void Merge(CollisionTarget2D a, CollisionTarget2D b)
        {
            while (old < previous.Count)
            {
                var prior = previous[old];
                if (prior.Phase == TouchPhase2D.Exit) { old++; continue; }
                int order = Compare(prior.A, a);
                if (order == 0) order = Compare(prior.B, b);
                if (order > 0) break;
                old++;
                if (order == 0 && prior.A == a && prior.B == b)
                {
                    next.Add(new(a, b, TouchPhase2D.Stay));
                    return;
                }
                End(prior);
            }
            next.Add(new(a, b, TouchPhase2D.Enter));
        }
        void End(TouchEvent2D prior)
        {
            if (prior.Phase != TouchPhase2D.Exit) next.Add(prior with { Phase = TouchPhase2D.Exit });
        }
    }

    private static int Compare(CollisionTarget2D a, CollisionTarget2D b) =>
        a.Tile.HasValue == b.Tile.HasValue ? a.Order.CompareTo(b.Order) : a.Tile.HasValue ? -1 : 1;
}
