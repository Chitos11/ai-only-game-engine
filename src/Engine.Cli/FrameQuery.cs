using System.Drawing;
using System.Globalization;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal static class FrameQuery
{
    private static string SpritePicking(bool scene3D) => scene3D
        ? "Sprites use the destination box. Transparent pixels cannot be queried. Use frame3d for individual 3D objects."
        : "Sprites use the destination box. Transparent pixels and individual 3D objects cannot be queried.";
    public static string Description(bool scene3D) => "Omitted visible means true. Missing entity, name, text or image means unset. " +
        "Bounds use screen coordinates and text uses its reference box. Use --detail true for local geometry, " +
        "transforms, clips and styles. Use --groups true to summarize by entity and name without --detail. " + SpritePicking(scene3D);

    internal static (int From, int Limit, bool Detail, bool Groups) Page(Dictionary<string, string> options)
    {
        int Number(string key, int fallback)
        {
            if (!options.TryGetValue(key, out string? text)) return fallback;
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) return value;
            throw new ArgumentException($"{key} must be a non-negative integer.");
        }
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");
        if (!bool.TryParse(options.GetValueOrDefault("--detail", "false"), out bool detail))
            throw new ArgumentException("--detail requires true or false.");
        if (!bool.TryParse(options.GetValueOrDefault("--groups", "false"), out bool groups))
            throw new ArgumentException("--groups requires true or false.");
        if (options.ContainsKey("--groups") && options.ContainsKey("--detail"))
            throw new ArgumentException("Use --groups or --detail separately.");
        return (from, limit, detail, groups);
    }

    public static object Read<TGame, TInput>(TGame game, Action<TGame, Frame2D> draw,
        Dictionary<string, string> options, SpriteImages? images = null, bool scene3D = false)
        where TGame : Simulation<TInput> where TInput : struct
    {
        var (from, limit, detail, groups) = Page(options);
        Vector2? at = null;
        if (options.TryGetValue("--at", out var point))
        {
            static bool Coordinate(string s, out float v) =>
                float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && float.IsFinite(v);
            if (point.Split(',') is not [var sx, var sy] || !Coordinate(sx, out float x) || !Coordinate(sy, out float y))
                throw new ArgumentException("--at requires finite coordinates x,y.");
            at = new(x, y);
        }
        string? entity = options.GetValueOrDefault("--entity"), name = options.GetValueOrDefault("--name");
        if (entity != null) game.World.Find(entity);

        var frame = Record<TGame, TInput>(game, draw, out bool hashChecked, images);
        if (groups) return Summarize(frame, game.Tick, hashChecked, entity, name, at, from, limit, scene3D);

        int matched = 0;
        List<object> commands = [];
        bool sprites = false;
        for (int position = 0; position < frame.Count; ++position)
        {
            int index = at.HasValue ? frame.Count - 1 - position : position;
            var command = frame[index];
            if (!Matches(command, entity, name) || at is { } p && !command.Covers(p)) continue;
            if (matched++ < from || commands.Count >= limit) continue;
            sprites |= command.Kind == Shape.Sprite;
            commands.Add(Describe(index, command, at.HasValue || command.Visible(frame.Width, frame.Height), detail));
        }
        int remaining = Math.Max(0, matched - from - commands.Count);
        return new
        {
            ok = true, game.Tick, frame.Width, frame.Height, total = frame.Count, matched, from, limit, remaining,
            next = remaining > 0 ? $"--from {from + commands.Count} --limit {limit}" : null,
            hashChecked, spritePicking = sprites ? SpritePicking(scene3D) : null, commands
        };
    }

    public static Frame2D Record<TGame, TInput>(TGame game, Action<TGame, Frame2D> draw, out bool hashChecked,
        SpriteImages? images = null)
        where TGame : Simulation<TInput> where TInput : struct
    {
        string? before = Hash(game);
        hashChecked = before != null;
        return Record<TGame, TInput>(game, draw, before, new Frame2D { Images = images });
    }

    private static string? Hash<TInput>(Simulation<TInput> game) where TInput : struct
    {
        try { return game.StateHash(); }
        catch (InvalidDataException) { return null; } // Legacy games can have unregistered state.
    }

    internal static bool Record<TInput>(Simulation<TInput> game, Action draw) where TInput : struct
    {
        string? before = Hash(game);
        long tick = game.Tick;
        try
        {
            draw();
            CheckState(game, before, tick);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new GameFailure(ex, tick, "frame");
        }
        return before != null;
    }

    private static void CheckState<TInput>(Simulation<TInput> game, string? before, long tick) where TInput : struct
    {
        if (game.Tick != tick || before != null && before != game.StateHash())
            throw new InvalidOperationException("Drawing changed the game state.");
    }

    // perf has already measured this hash, so it can also be used for the mutation check.
    internal static Frame2D Record<TGame, TInput>(TGame game, Action<TGame, Frame2D> draw, string? before, Frame2D frame)
        where TGame : Simulation<TInput> where TInput : struct
    {
        long tick = game.Tick;
        try
        {
            draw(game, frame);
            CheckState(game, before, tick);
            frame.End(id => game.World.Entities.Any(e => e.Id == id));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new GameFailure(ex, tick, "frame");
        }
        return frame;
    }

    public static bool Matches(DrawCommand c, string? entity, string? name) =>
        (entity == null || c.Entity == entity) && (name == null || c.Name == name);

    private static object Summarize(Frame2D frame, long tick, bool hashChecked, string? entity, string? name,
        Vector2? at, int from, int limit, bool scene3D)
    {
        // Group indices so a large background doesn't duplicate every draw command.
        var all = Enumerable.Range(0, frame.Count).ToLookup(i => (frame[i].Entity, frame[i].Name));
        int matched = 0;
        bool sprites = false;
        List<object> groups = [];
        foreach (var group in all)
        {
            if (!Matches(frame[group.First()], entity, name)) continue;
            IEnumerable<int> members = group;
            if (at is { } p)
            {
                var hits = group.Where(i => frame[i].Covers(p)).ToArray();
                if (hits.Length == 0) continue;
                members = hits;
            }
            if (matched++ < from || groups.Count >= limit) continue;

            int count = 0, visibleCount = 0;
            RectangleF? bounds = null;
            List<string> texts = [];
            foreach (int i in members)
            {
                var command = frame[i];
                count++;
                sprites |= command.Kind == Shape.Sprite;
                if (command.Text is { } text) texts.Add(text.Value);
                if (!at.HasValue && !command.Visible(frame.Width, frame.Height)) continue;
                visibleCount++;
                var box = command.Bounds();
                bounds = bounds is { } previous ? RectangleF.Union(previous, box) : box;
            }
            groups.Add(new
            {
                group.Key.Entity, group.Key.Name, count, visibleCount,
                bounds = bounds.HasValue ? Box(bounds.Value) : null, texts
            });
        }
        int remaining = Math.Max(0, matched - from - groups.Count);
        return new
        {
            ok = true, tick, frame.Width, frame.Height, total = all.Count, matched, from, limit, remaining,
            next = remaining > 0 ? $"--from {from + groups.Count} --limit {limit}" : null,
            hashChecked, spritePicking = sprites ? SpritePicking(scene3D) : null, groups
        };
    }

    // Stabilize subpixel arithmetic across runtimes. Rendering and picking keep the original floats.
    private static double Pixel(float n) => Math.Round((double)n, 3) + 0d;
    private static object Point(Vector2 p) => new { x = Pixel(p.X), y = Pixel(p.Y) };
    public static object Box(RectangleF box) =>
        new { x = Pixel(box.X), y = Pixel(box.Y), width = Pixel(box.Width), height = Pixel(box.Height) };
    private static string Argb(Color color) => $"#{color.ToArgb():X8}";

    private static object Describe(int index, DrawCommand c, bool visible, bool detail)
    {
        var row = new Dictionary<string, object?>
        {
            ["index"] = index, ["kind"] = c.Kind, ["bounds"] = Box(c.Bounds()), ["color"] = Argb(c.Color)
        };
        if (detail || c.Entity != null) row["entity"] = c.Entity;
        if (detail || c.Name != null) row["name"] = c.Name;
        if (detail || !visible) row["visible"] = visible;
        if (c.Text != null) row["text"] = c.Text.Value;
        if (c.Image != null) row["image"] = c.Image;
        if (c.Text?.MeasurementError is { } error) row["measurementError"] = error;
        if (!detail) return row;

        var m = c.World;
        row["transform"] = new[] { Pixel(m.M11), Pixel(m.M12), Pixel(m.M21), Pixel(m.M22), Pixel(m.M31), Pixel(m.M32) };
        row["clips"] = c.Clips().Select(points => points.Select(Point));
        if (c.Layer?.Smooth is { } smooth) row["smooth"] = smooth;
        if (c.Layer?.Pixelated is { } pixelated) row["pixelated"] = pixelated;
        if (c.Points.IsEmpty) row["box"] = Box(c.Box);
        else row["points"] = c.Points.ToArray().Select(p => Point(p.ToVector2()));
        if (c.Stroke > 0) row["stroke"] = c.Stroke;
        if (!c.Dashes.IsEmpty) row["dashes"] = c.Dashes.ToArray();
        if (c.Kind == Shape.Arc)
        {
            row["start"] = c.Start;
            row["sweep"] = c.Sweep;
        }
        if (c.Gradient is { } gradient)
        {
            row["endColor"] = Argb(gradient.EndColor);
            if (!gradient.Stops.IsEmpty)
                row["stops"] = gradient.Stops.ToArray().Select(s => new { s.Position, color = Argb(s.Color) });
            if (gradient.Start is { } a && gradient.End is { } b)
            {
                row["from"] = Point(a.ToVector2());
                row["to"] = Point(b.ToVector2());
            }
            else if (c.Kind == Shape.LinearGradient) row["angle"] = gradient.Angle;
            else row["profile"] = "sigmaBell";
        }
        if (c.Text is { } text)
        {
            row["font"] = text.Font;
            row["size"] = text.Size;
            row["bold"] = text.Bold;
            row["align"] = text.Align;
            row["pointAnchor"] = text.PointAnchor;
            row["referenceBoxOnly"] = true;
        }
        if (c.Kind == Shape.Sprite)
        {
            if (c.Clip != null)
            {
                row["clip"] = c.Clip;
                row["clipIndex"] = c.ClipIndex;
            }
            row["source"] = Box(c.Source);
            row["flipX"] = c.FlipX;
            row["flipY"] = c.FlipY;
            row["ignoresTransparentPixels"] = true;
        }
        return row;
    }
}
