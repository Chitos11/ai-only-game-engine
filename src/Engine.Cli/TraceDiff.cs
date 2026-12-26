using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Cli;

internal sealed record TraceComparison(bool Ok, long ComparedTicks, long? Tick, long? LastEqualTick,
    object Conditions, object? Input, TraceEnd BeforeEnd, TraceEnd AfterEnd, int DifferenceCount,
    IReadOnlyList<object> Differences,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? FirstSceneTick = null);

internal sealed class TraceDiff
{
    private readonly List<object> _differences = [];
    private int _count;

    public static TraceComparison Compare(TraceSource before, TraceSource after)
    {
        var a = before.Header;
        var b = after.Header;
        if (a.TickRate != b.TickRate)
            throw new InvalidDataException($"Trace tick rates differ ({a.TickRate} and {b.TickRate}).");
        var selection = a.Selection;
        if (selection.From != b.Selection.From || selection.To != b.Selection.To ||
            selection.Every != b.Selection.Every || selection.Entity != b.Selection.Entity ||
            !selection.Fields.SequenceEqual(b.Selection.Fields))
            throw new InvalidDataException("Trace selections differ. Use the same range, interval, entity and fields.");

        var conditions = new Dictionary<string, object>();
        void Condition(string name, object? left, object? right)
        {
            if (!Equals(left, right)) conditions.Add(name, new { before = left, after = right });
        }
        Condition("engineVersion", a.EngineVersion, b.EngineVersion);
        Condition("gameVersion", a.GameVersion, b.GameVersion);
        Condition("sceneHash", a.SceneHash, b.SceneHash);
        Condition("seed", a.Seed, b.Seed);

        var diff = new TraceDiff();
        long compared = 0;
        long? lastEqual = null, firstState = null, firstInput = null, firstScene = null;
        object? input = null;
        using var left = before.Frames().GetEnumerator();
        using var right = after.Frames().GetEnumerator();
        // Drain both sources even after a mismatch. A truncated tail invalidates the comparison.
        bool hasLeft = left.MoveNext(), hasRight = right.MoveNext();
        while (hasLeft || hasRight)
        {
            bool advanceLeft = !hasRight || hasLeft && left.Current.Tick <= right.Current.Tick;
            bool advanceRight = !hasLeft || hasRight && right.Current.Tick <= left.Current.Tick;
            if (advanceLeft && advanceRight)
            {
                var x = left.Current;
                var y = right.Current;
                compared++;
                if (input == null && x.Input?.GetRawText() != y.Input?.GetRawText())
                {
                    firstInput = x.Tick;
                    input = new { x.Tick, before = x.Input, after = y.Input };
                }
                if (firstScene == null && x.Scene != y.Scene) firstScene = x.Tick;
                if (firstState == null)
                {
                    diff.CompareState(x, y, selection.IsFiltered());
                    if (diff._count != 0) firstState = x.Tick;
                    else if (firstInput == null) lastEqual = x.Tick;
                }
            }
            if (advanceLeft) hasLeft = left.MoveNext();
            if (advanceRight) hasRight = right.MoveNext();
        }

        long? endDifference = before.End == after.End ? null : Math.Min(before.End.Tick, after.End.Tick);
        long? tick = firstState ?? firstInput ?? endDifference;
        return new(tick == null, compared, tick, lastEqual, conditions, input, before.End, after.End,
            diff._count, diff._differences, firstScene);
    }

    private void Add(object difference)
    {
        if (++_count <= 20) _differences.Add(difference);
    }

    private void CompareState(TraceFrame before, TraceFrame after, bool filtered)
    {
        if (before.Scene != after.Scene)
            Add(new { kind = "scene", before = before.Scene, after = after.Scene });
        if (before.SceneStartTick != after.SceneStartTick)
            Add(new { kind = "sceneStartTick", before = before.SceneStartTick, after = after.SceneStartTick });
        var left = before.Entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var right = after.Entities.ToDictionary(e => e.Id, StringComparer.Ordinal);
        var oldOrder = before.Entities.Select(e => e.Id).Where(right.ContainsKey).ToArray();
        var newOrder = after.Entities.Select(e => e.Id).Where(left.ContainsKey).ToArray();
        for (int i = 0; i < oldOrder.Length; i++)
            if (oldOrder[i] != newOrder[i])
            {
                Add(new { kind = "order", entity = oldOrder[i], before = oldOrder, after = newOrder });
                break;
            }

        foreach (string id in Keys(left, right))
        {
            left.TryGetValue(id, out var x);
            right.TryGetValue(id, out var y);
            if (x == null || y == null)
                Add(new { kind = "entity", entity = id, before = x, after = y, missing = x == null ? "before" : "after" });
            else CompareValues(id, x.Components, y.Components);
        }
        CompareValues(null, before.Resources, after.Resources);
        if (_count == 0 && before.Hash != after.Hash)
            Add(new
            {
                kind = filtered ? "unselected" : "hashOnly",
                message = filtered ? "State outside the selection differs." :
                    "Snapshot-only data differs. Check spawn order counters and type versions.",
                before = before.Hash, after = after.Hash
            });
    }

    private static IEnumerable<string> Keys<T>(IReadOnlyDictionary<string, T> before,
        IReadOnlyDictionary<string, T> after) =>
        before.Keys.Union(after.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal);

    private void CompareValues(string? id, IReadOnlyDictionary<string, JsonElement> before,
        IReadOnlyDictionary<string, JsonElement> after)
    {
        foreach (string name in Keys(before, after))
        {
            before.TryGetValue(name, out var x);
            after.TryGetValue(name, out var y);
            CompareField(id, name, "", x, y);
        }
    }

    private void CompareField(string? id, string name, string path, JsonElement x, JsonElement y)
    {
        if (x.ValueKind == y.ValueKind)
        {
            if (x.GetRawText() == y.GetRawText()) return;
            switch (x.ValueKind)
            {
                case JsonValueKind.Object:
                    var left = x.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                    var right = y.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
                    foreach (string member in Keys(left, right))
                    {
                        left.TryGetValue(member, out var a);
                        right.TryGetValue(member, out var b);
                        CompareField(id, name, path == "" ? member : $"{path}.{member}", a, b);
                    }
                    return;
                case JsonValueKind.Array:
                    var items = x.EnumerateArray();
                    var others = y.EnumerateArray();
                    int length = Math.Max(x.GetArrayLength(), y.GetArrayLength());
                    for (int i = 0; i < length; i++)
                        CompareField(id, name, $"{path}[{i}]", items.MoveNext() ? items.Current : default,
                            others.MoveNext() ? others.Current : default);
                    return;
            }
        }
        bool missingLeft = x.ValueKind == JsonValueKind.Undefined;
        bool missingRight = y.ValueKind == JsonValueKind.Undefined;
        Add(new
        {
            kind = "value", entity = id, component = id == null ? null : name, resource = id == null ? name : null,
            path, before = missingLeft ? (JsonElement?)null : x, after = missingRight ? (JsonElement?)null : y,
            missing = missingLeft ? "before" : missingRight ? "after" : null
        });
    }
}
