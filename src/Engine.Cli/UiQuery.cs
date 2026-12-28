using System.Drawing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Cli;

internal sealed record UiRejected(string Name, string Reason, long Tick, string Hash, bool WindowOnly)
{
    public bool Ok => false;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Hint => Reason == "scrolledOut" ? $"Use --reveal {Name} before pressing." : null;
}

internal static class UiQuery
{
    public static object Read<TGame, TInput>(UiSession<TGame, TInput> ui, TGame game,
        Dictionary<string, string> options, Func<JsonElement> state, Func<TInput> nextInput,
        Recording<TInput>? tape, ReplayMetadata? initial)
        where TGame : Simulation<TInput> where TInput : struct
    {
        bool Flag(string key) => bool.TryParse(options.GetValueOrDefault(key, "false"), out bool value)
            ? value : throw new ArgumentException($"{key} requires true or false.");
        bool measure = Flag("--measure"), overflow = Flag("--overflow");
        if (overflow && options.Keys.Any(k => k is "--name" or "--at" or "--press" or "--submit"))
            throw new ArgumentException("Use --overflow true separately from --name, --at, --press and --submit.");
        Size size = ui.Canvas;
        if (ui.View == null && options.TryGetValue("--size", out var dimensions))
        {
            if (dimensions.Split('x') is not [var w, var h] ||
                !int.TryParse(w, NumberStyles.None, CultureInfo.InvariantCulture, out int width) ||
                !int.TryParse(h, NumberStyles.None, CultureInfo.InvariantCulture, out int height))
                throw new ArgumentException("--size requires WIDTHxHEIGHT.");
            size = new(width, height);
        }
        string hash = ui.Layout.AllLanguages ? game.StateHash() : ui.Inspect(game, size);
        // A named lookup can bind an extra row outside Inspect's visible page.
        UiElement Lookup(string key)
        {
            var element = ui.Layout[key];
            if (element.Row != null && !element.Visible && game.StateHash() != hash)
                throw new InvalidDataException("UI binding changed the game state.");
            return element;
        }
        bool submit = options.TryGetValue("--submit", out string? name);
        if (submit || options.TryGetValue("--press", out name))
        {
            if (options.Keys.Any(k => k is "--name" or "--at" or "--from" or "--limit" or "--measure"))
                throw new ArgumentException("Use --press separately from list filters.");
            var button = Lookup(name!);
            var field = submit ? button : button.Submit;
            string? reason = submit && button.Input == null ? "notInput" :
                !submit && button.Input != null ? "useSubmit" : button.Reason ?? field?.Reason ??
                (button.WindowOnly ? "windowOnly" : game.Finished ? "finished" : null);
            string value = "";
            if (field?.Input is { } edit && reason == null)
                reason = edit.Check(submit ? options["--text"] : edit.Value, out value);
            if (reason != null) return new UiRejected(name!, reason, game.Tick, hash, button.WindowOnly);
            string? target = options.GetValueOrDefault("--record");
            if (target != null && !string.Equals(Path.GetExtension(target), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("--record requires a new .json file.");
            using var pending = target == null ? null : new PendingFile(target, "--record");
            var before = state();
            TInput input = field == null ? ui.Press(button, nextInput()) : ui.Submit(field, value, nextInput());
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
        if (tape != null) throw new ArgumentException("--record requires --press or --submit.");
        IEnumerable<UiElement> Texts()
        {
            var layout = ui.Layout;
            if (!layout.AllLanguages)
            {
                foreach (var element in layout.TextElements()) yield return element;
                yield break;
            }
            foreach (string language in layout.Translations!.Codes)
            {
                layout.ChangeLanguage(language);
                ui.Inspect(game, size);
                foreach (var element in layout.TextElements()) yield return element;
            }
        }

        var page = List(ui.Layout, options, size, game.Tick, hash,
            options.TryGetValue("--name", out var filter) ? Lookup(filter) : null, measure, overflow ? Texts() : null);
        if (overflow && hash != game.StateHash()) throw new InvalidDataException("UI binding changed the game state.");
        return page;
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

    private static object List(UiLayout layout, Dictionary<string, string> options, Size size, long tick, string hash,
        UiElement? filter, bool measure, IEnumerable<UiElement>? texts)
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
        if (texts != null)
        {
            int total = 0, matched = 0;
            var problems = new List<object>();
            foreach (var item in texts)
            {
                if (item.Text.Length == 0) continue;
                total++;
                var measurement = layout.Measure(item);
                if (measurement?.Fits == true) continue;
                if (matched++ < from || problems.Count >= limit) continue;
                var problem = JsonObject.Create(GameJson.ToElement(new { item.Name, item.Kind, item.Text,
                    measurementSource = layout.Source(item), measurement, measurementError = measurement == null ? layout.TextError : null }))!;
                if (layout.Language != null)
                {
                    problem["language"] = layout.Language;
                    problem["key"] = item.TextKey;
                }
                problems.Add(problem);
            }
            int left = Math.Max(0, matched - from - problems.Count);
            string selection = layout.AllLanguages ? " --language all" :
                layout.Language == null ? "" : $" --language {layout.Language}";
            var page = JsonObject.Create(GameJson.ToElement(new
            {
                ok = matched == 0, tick, hash, size.Width, size.Height, total, matched, from, limit,
                remaining = left, next = left > 0 ? $"--overflow true{selection} --from {from + problems.Count} --limit {limit}" : null,
                elements = problems
            }))!;
            if (layout.AllLanguages) page["languages"] = JsonArray.Create(GameJson.ToElement(layout.Translations!.Codes));
            else if (layout.Language != null) page["language"] = layout.Language;
            return page;
        }
        IEnumerable<UiElement> items = layout.Elements;
        if (filter != null) items = [filter];
        PointF? point = null;
        if (options.TryGetValue("--at", out var at))
        {
            static bool Coordinate(string s, out float value) =>
                float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);
            if (at.Split(',') is not [var a, var b] || !Coordinate(a, out float x) || !Coordinate(b, out float y))
                throw new ArgumentException("--at requires finite coordinates x,y.");
            var p = new PointF(x, y);
            point = p;
            items = items.Reverse().Where(item => item.Visible && ((RectangleF)(item.Row == null ? item.Bounds : item.VisibleBounds)).Contains(p));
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
        var result = new
        {
            ok = true, tick, hash, size.Width, size.Height, total = layout.Elements.Count, matched = all.Length,
            from, limit, remaining, next = remaining > 0 ? $"--from {from + elements.Length} --limit {limit}" : null,
            elements
        };
        JsonObject? measured = null;
        if (layout.Language != null)
        {
            measured = JsonObject.Create(GameJson.ToElement(result))!;
            measured["language"] = layout.Language;
            for (int i = 0; i < elements.Length; i++)
                measured["elements"]![i]!["key"] = all[from + i].TextKey;
        }
        for (int i = 0; i < elements.Length; i++)
        {
            var item = all[from + i];
            if (item.Input is { } input)
            {
                measured ??= JsonObject.Create(GameJson.ToElement(result))!;
                var info = measured["elements"]![i]!;
                info["draft"] = input.Draft;
                info["cursor"] = input.Cursor;
                info["editing"] = layout.Editing == item;
                info["maxLength"] = input.MaxLength;
                info["accept"] = input.Integer ? "integer" : "text";
                info["keepEditing"] = input.KeepEditing;
            }
            if (item.Submit != null)
            {
                measured ??= JsonObject.Create(GameJson.ToElement(result))!;
                measured["elements"]![i]!["submit"] = item.Submit.Name;
            }
            if ((!measure && !item.Wrap) || item.Kind is not ("button" or "text" or "input") ||
                item.Reason == "hidden" || item.Text.Length == 0) continue;
            layout.SizeForQuery(item);
            measured ??= JsonObject.Create(GameJson.ToElement(result))!;
            var row = measured["elements"]![i]!;
            row["measurementSource"] = layout.Source(item);
            if (layout.Measure(item) is { } metrics) row["measurement"] = JsonObject.Create(GameJson.ToElement(metrics));
            else row["measurementError"] = layout.TextError;
        }
        if (layout.Lists.Length == 0 && measured == null) return result;
        var body = measured ?? JsonObject.Create(GameJson.ToElement(result))!;
        if (layout.Lists.Length == 0) return body;
        body["lists"] = JsonArray.Create(GameJson.ToElement(layout.Lists.Select(list => new
        {
            list.Owner.Name, total = list.Keys.Count, list.Offset,
            firstKey = list.First < list.Stop ? list.Keys[list.First] : null,
            lastKey = list.First < list.Stop ? list.Keys[list.Stop - 1] : null
        })));
        return body;
    }
}
