using System.Drawing;
using System.Globalization;
using System.Text.Json;
using Engine.Core;

namespace Engine.Cli;

internal sealed record UiRejected(string Name, string Reason, long Tick, string Hash, bool WindowOnly)
{
    public bool Ok => false;
}

internal static class UiQuery
{
    public static object Read<TGame, TInput>(UiSession<TGame, TInput> ui, TGame game,
        Dictionary<string, string> options, Func<JsonElement> state, Func<TInput> nextInput,
        Recording<TInput>? tape, ReplayMetadata? initial)
        where TGame : Simulation<TInput> where TInput : struct
    {
        Size size = ui.Canvas;
        if (ui.View == null && options.TryGetValue("--size", out var dimensions))
        {
            if (dimensions.Split('x') is not [var w, var h] ||
                !int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
                !int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out int height))
                throw new ArgumentException("--size requires WIDTHxHEIGHT.");
            size = new(width, height);
        }
        string hash = ui.Inspect(game, size);
        if (options.TryGetValue("--press", out string? name))
        {
            if (options.Keys.Any(k => k is "--name" or "--at" or "--from" or "--limit"))
                throw new ArgumentException("Use --press separately from list filters.");
            var button = ui.Layout[name];
            string? reason = button.Reason ?? (button.WindowOnly ? "windowOnly" : game.Finished ? "finished" : null);
            if (reason != null) return new UiRejected(name, reason, game.Tick, hash, button.WindowOnly);
            string? target = options.GetValueOrDefault("--record");
            if (target != null && !string.Equals(Path.GetExtension(target), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--record requires a new .json file.");
            using var pending = target == null ? null : new PendingFile(target, "--record");
            var before = state();
            TInput input = ui.Press(button, nextInput());
            game.Step(input);
            var after = state();
            var changed = Changes(before, after);
            string final = game.StateHash();
            if (pending != null)
            {
                tape!.Append(input);
                new Replay<TInput>(tape.Segments.ToArray(), initial).Write(pending.Stream);
                pending.Publish();
            }
            return new { ok = true, name, game.Tick, input, beforeHash = hash, hash = final, changed };
        }
        if (tape != null) throw new ArgumentException("--record requires --press.");
        return List(ui.Layout, options, size, game.Tick, hash);
    }

    // Match the game's public inspection view, including added or removed top-level fields.
    private static object Changes(JsonElement before, JsonElement after)
    {
        if (before.ValueKind != JsonValueKind.Object || after.ValueKind != JsonValueKind.Object)
            return JsonElement.DeepEquals(before, after) ? Array.Empty<object>() : [new { field = "$", before, after }];
        var keys = before.EnumerateObject().Select(p => p.Name).Union(after.EnumerateObject().Select(p => p.Name));
        var changes = new List<object>();
        foreach (var key in keys)
        {
            bool had = before.TryGetProperty(key, out var a), has = after.TryGetProperty(key, out var b);
            if (!had || !has || !JsonElement.DeepEquals(a, b))
                changes.Add(new { field = key, before = had ? a : (JsonElement?)null, after = has ? b : (JsonElement?)null });
        }
        return changes;
    }

    private static object List(UiLayout layout, Dictionary<string, string> options, Size size, long tick, string hash)
    {
        int Number(string key, int fallback)
        {
            if (!options.TryGetValue(key, out var s)) return fallback;
            if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out int n))
                throw new ArgumentException($"{key} must be a non-negative integer.");
            return n;
        }
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");
        IEnumerable<UiElement> items = layout.Elements;
        if (options.TryGetValue("--name", out var filter)) items = [layout[filter]];
        PointF? point = null;
        if (options.TryGetValue("--at", out var at))
        {
            static bool Coordinate(string s, out float value) =>
                float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
            if (at.Split(',') is not [var a, var b] || !Coordinate(a, out float x) || !Coordinate(b, out float y))
                throw new ArgumentException("--at requires finite coordinates x,y.");
            var p = new PointF(x, y);
            point = p;
            items = items.Reverse().Where(item => item.Visible && ((RectangleF)item.Bounds).Contains(p));
        }
        var hit = layout.HitTest(point);
        var all = items.ToArray();
        var elements = all.Skip(from).Take(limit).Select(item =>
        {
            string? reason = item.Reason;
            if (point is { } p && item.CanPress && hit != item)
                reason = new RectangleF(0, 0, size.Width, size.Height).Contains(p) ? "covered" : "offscreen";
            return new { item.Name, item.Kind, bounds = FrameQuery.Box(item.Bounds), item.Text,
                item.Visible, item.Enabled, item.WindowOnly, canPress = reason == null, reason };
        }).ToArray();
        int remaining = Math.Max(0, all.Length - from - elements.Length);
        return new
        {
            ok = true, tick, hash, size.Width, size.Height, total = layout.Elements.Count, matched = all.Length,
            from, limit, remaining, next = remaining > 0 ? $"--from {from + elements.Length} --limit {limit}" : null,
            elements
        };
    }
}
