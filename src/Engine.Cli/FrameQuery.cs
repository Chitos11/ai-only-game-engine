using System.Drawing;
using System.Globalization;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal static class FrameQuery
{
    private const string SpritePicking = "Sprites use the destination box. Transparent pixels and individual 3D objects cannot be queried.";
    public const string Description = "Omitted visible means true. Missing entity, name, text or image means unset. " +
        "Bounds use screen coordinates and text uses its reference box. Use --detail true for local geometry, " +
        "transforms, clips and styles. " + SpritePicking;

    public static object Read<TGame, TInput>(TGame game, Action<TGame, Frame2D> draw,
        Dictionary<string, string> options) where TGame : Simulation<TInput> where TInput : struct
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

        long tick = game.Tick;
        string? before;
        try { before = game.StateHash(); }
        catch (InvalidDataException) { before = null; } // Legacy games can have unregistered state.
        var frame = new Frame2D();
        try
        {
            draw(game, frame);
            if (game.Tick != tick || before != null && before != game.StateHash())
                throw new InvalidOperationException("Drawing changed the game state.");
            frame.End(id => game.World.Entities.Any(e => e.Id == id));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new GameFailure(ex, tick, "frame");
        }

        int matched = 0;
        List<object> commands = [];
        bool sprites = false;
        for (int position = 0; position < frame.Count; ++position)
        {
            int index = at.HasValue ? frame.Count - 1 - position : position;
            var command = frame[index];
            if (entity != null && command.Entity != entity || name != null && command.Name != name) continue;
            if (at is { } p && (p.X < 0 || p.Y < 0 || p.X >= frame.Width || p.Y >= frame.Height ||
                !command.Covers(p))) continue;
            if (matched++ < from || commands.Count >= limit) continue;
            sprites |= command.Kind == Shape.Sprite;
            commands.Add(Describe(index, command, at.HasValue || command.Visible(frame.Width, frame.Height), detail));
        }
        int remaining = Math.Max(0, matched - from - commands.Count);
        return new
        {
            ok = true, tick, frame.Width, frame.Height, total = frame.Count, matched, from, limit, remaining,
            next = remaining > 0 ? $"--from {from + commands.Count} --limit {limit}" : null,
            hashChecked = before != null, spritePicking = sprites ? SpritePicking : null, commands
        };
    }

    // Stabilize subpixel arithmetic across runtimes. Rendering and picking keep the original floats.
    private static double Pixel(float n) => Math.Round((double)n, 3) + 0d;
    private static object Point(Vector2 p) => new { x = Pixel(p.X), y = Pixel(p.Y) };
    private static object Box(RectangleF box) =>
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
            row["source"] = Box(c.Source);
            row["flipX"] = c.FlipX;
            row["flipY"] = c.FlipY;
            row["ignoresTransparentPixels"] = true;
        }
        return row;
    }
}
