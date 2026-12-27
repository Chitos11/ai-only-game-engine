using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;

namespace Engine.TwoD;

public sealed partial class CollisionSpace2D
{
    private readonly record struct Rule(uint Bit, uint Blocks, uint Touches);
    private readonly record struct Entry(CollisionTarget2D Id, CollisionBody2D? Body, CollisionShape Tile)
    {
        public bool Enabled => Body?.Enabled ?? true;
        public string Layer => Body?.Layer ?? Id.Layer;
        public CollisionTarget2D Target => Id with { Layer = Layer };
        public CollisionShape Shape => Body == null ? Tile : CollisionShape.Of(Body);
    }

    private readonly World world;
    private readonly CollisionHistory history;
    private readonly Dictionary<string, Rule> rules = new(StringComparer.Ordinal);
    private readonly List<string> tileLayers = [];
    private readonly List<Entry> tiles = [], entries = [];
    private readonly Dictionary<string, int> indices = new(StringComparer.Ordinal);
    private readonly CollisionGrid grid = new();
    private long version = -1;
    private int registered;
    private List<TouchEvent2D> next = [];
    private readonly List<string> expired = [];

    /// <summary>Diagnostic counter for actual shape comparisons. Never saved.</summary>
    public long NarrowPhaseTests { get; private set; }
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
            tiles.Add(new(new(layer, null, tiles.Count, tiles.Count), null, new(r, 0)));
        registered++;
        version = -1;
    }

    // A structural change can replace an entity while preserving both its ID and the total count.
    private void Sync()
    {
        if (registered < tileLayers.Count)
            throw new InvalidOperationException($"Call RegisterTiles for '{tileLayers[registered]}' after load or restore.");
        if (version == world.StructureVersion) return;
        entries.Clear();
        indices.Clear();
        entries.AddRange(tiles);
        foreach (var entity in world.Entities)
        {
            if (!entity.Has<CollisionBody2D>()) continue;
            var body = entity.Get<CollisionBody2D>();
            CheckBody(body, static (field, message) => throw new ArgumentException($"{field}: {message}"));
            GetRule(body.Layer);
            indices.Add(entity.Id, entries.Count);
            entries.Add(new(new(body.Layer, entity.Id, entity.Order), body, default));
        }
        grid.Clear(entries.Count);
        for (int i = 0; i < entries.Count; i++) grid.Add(i, entries[i].Shape);
        version = world.StructureVersion;
    }

    private int Index(string id) => indices.TryGetValue(id, out int index) ? index :
        throw new KeyNotFoundException($"No collision body for '{id}'.");

    public void Teleport(string id, Vector2 center)
    {
        if (!Finite(center)) throw new ArgumentOutOfRangeException(nameof(center));
        Sync();
        int index = Index(id);
        var entry = entries[index];
        var before = entry.Shape;
        entry.Body!.Center = center;
        grid.Move(index, before, entry.Shape);
        history.Moves.Remove(id);
    }

    public CollisionMove2D? LastMove(string id)
    {
        Sync();
        var entry = entries[Index(id)];
        return history.Moves.TryGetValue(id, out var saved) && saved.Order == entry.Id.Order ? saved.Move : null;
    }

    /// <summary>Move this body only. Later movers see its updated position.</summary>
    public CollisionMove2D Move(string id, float seconds)
    {
        if (!float.IsFinite(seconds) || seconds < 0) throw new ArgumentOutOfRangeException(nameof(seconds));
        Sync();
        int index = Index(id);
        var entry = entries[index];
        var body = entry.Body!;
        var delta = body.Velocity * seconds;
        if (!Finite(body.Center + delta)) throw new InvalidOperationException("Invalid position or velocity.");
        var original = entry.Shape;
        uint blocks = GetRule(entry.Layer).Blocks;
        bool inside = false;
        var x = Sweep(true, delta.X);
        var y = Sweep(false, delta.Y);
        body.Velocity = new(x == null ? body.Velocity.X : 0, y == null ? body.Velocity.Y : 0);
        grid.Move(index, original, entry.Shape);
        Contact2D blocked = (x == null ? Contact2D.None : delta.X > 0 ? Contact2D.Right : Contact2D.Left) |
                            (y == null ? Contact2D.None : delta.Y > 0 ? Contact2D.Down : Contact2D.Up);
        CollisionMove2D result = new(blocked, x, y, inside);
        history.Moves[id] = new(entry.Id.Order, result);
        return result;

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
                foreach (int other in grid.Find(entries.Count, shape, path))
                {
                    var wall = entries[other];
                    if (other == index || !wall.Enabled || (blocks & GetRule(wall.Layer).Bit) == 0) continue;
                    NarrowPhaseTests++;
                    var obstacle = wall.Shape;
                    if (original.Intersects(obstacle)) { inside = true; continue; }
                    if (amount == 0 || !shape.Stop(obstacle, start, end, horizontal, amount > 0, out float at)) continue;
                    if (nearest == null || at != end) nearest = wall.Target;
                    end = at;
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
        NarrowPhaseTests++;
        return shape.Intersects(b.Shape, inclusive: true);
    }

    // The current geometry can differ from the last event stream, especially
    // at tick zero. Inspecting it must not consume the next enter or exit.
    internal void Inspect(string id, string? layer, List<CollisionTarget2D> contacts, List<CollisionTarget2D> overlaps)
    {
        Sync();
        if (layer != null) GetRule(layer);
        int index = Index(id);
        var body = entries[index];
        if (!body.Enabled) return;
        var rule = GetRule(body.Layer);
        var shape = body.Shape;
        foreach (int i in grid.Find(entries.Count, shape))
        {
            var other = entries[i];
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
        for (int i = 0; i < entries.Count; i++)
        {
            var a = entries[i];
            if (!a.Enabled) continue;
            var rule = GetRule(a.Layer);
            var shape = a.Shape;
            foreach (int j in grid.Find(entries.Count, shape))
            {
                if (j <= i) continue;
                var b = entries[j];
                if (Touching(rule, shape, b)) Merge(a.Target, b.Target);
            }
        }
        while (old < previous.Count) End(previous[old++]);
        (history.Events, next) = (next, previous);
        history.Tick = tick;
        expired.Clear();
        foreach (var (id, saved) in history.Moves)
            if (!indices.TryGetValue(id, out int index) || entries[index].Id.Order != saved.Order) expired.Add(id);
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
        static int Compare(CollisionTarget2D a, CollisionTarget2D b) =>
            a.Tile.HasValue == b.Tile.HasValue ? a.Order.CompareTo(b.Order) : a.Tile.HasValue ? -1 : 1;
    }
}
