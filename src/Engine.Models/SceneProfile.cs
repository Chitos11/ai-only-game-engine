using System.Drawing;
using System.Globalization;
using System.Numerics;
using Engine.Cli;
using Engine.Core;
using Engine.ThreeD;
using Item = Engine.Models.SceneRecorder.Item;

namespace Engine.Models;

public static class SceneProfile
{
    /// <summary>Share the same scene size and draw callback between the display and headless queries.</summary>
    public static SceneProfile<TGame> Create<TGame>(int width, int height, Action<TGame, IRenderer3D> draw)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(draw);
        return new(width, height, draw);
    }
}

public sealed class SceneProfile<TGame> : SceneSource<TGame>
{
    public int Width { get; }
    public int Height { get; }
    public Action<TGame, IRenderer3D> Draw { get; }

    internal SceneProfile(int width, int height, Action<TGame, IRenderer3D> draw) =>
        (Width, Height, Draw) = (width, height, draw);

    internal override object Query(TGame game, World world, long tick, Dictionary<string, string> options,
        Func<Action, bool> record)
    {
        var (from, limit, detail, groups) = FrameQuery.Page(options);
        string? state = options.GetValueOrDefault("--state"), model = options.GetValueOrDefault("--model");
        string? name = options.GetValueOrDefault("--name"), entity = options.GetValueOrDefault("--entity");
        if (state is not (null or "visible" or "hidden" or "outside"))
            throw new ArgumentException("--state requires visible, hidden or outside.");
        if (entity != null) world.Find(entity);
        int? at = null;
        if (options.TryGetValue("--at", out var point))
        {
            if (point.Split(',') is not [var sx, var sy] ||
                !int.TryParse(sx, NumberStyles.None, CultureInfo.InvariantCulture, out int x) || x >= Width ||
                !int.TryParse(sy, NumberStyles.None, CultureInfo.InvariantCulture, out int y) || y >= Height)
                throw new ArgumentException($"--at requires an integer pixel X,Y inside the {Width}x{Height} 3D scene.");
            at = checked(y * Width + x);
        }

        var view = new SceneRecorder(Width, Height, world);
        bool hashChecked = record(() =>
        {
            Draw(game, view);
            view.End();
        });
        var camera = view.Camera;
        var all = view.Items;
        var hit = at.HasValue ? view.Pick(at.Value) : null;
        bool Matches(Item item) => (!at.HasValue || item == hit)
            && (state == null || item.State == state) && (model == null || item.Model == model)
            && (entity == null || item.Entity == entity) && (name == null || item.Name == name);

        var result = new Dictionary<string, object?>
        {
            ["ok"] = true, ["tick"] = tick, ["width"] = Width, ["height"] = Height,
            ["coordinates"] = "3D scene pixels from the top left, before placement or scaling on the 2D screen.",
            ["camera"] = new
            {
                position = Vector(camera.Position),
                direction = Vector(camera.ScreenRay(new(Width / 2f, Height / 2f), Width, Height).Direction),
                fieldOfView = Round(camera.FieldOfView), near = Round(camera.Near), far = Round(camera.Far)
            },
            ["sun"] = new
            {
                direction = Vector(view.Sun.Direction),
                ambient = view.Sun.Ambient,
                shadowDistance = view.Sun.ShadowDistance
            },
            ["objectsTotal"] = all.Count, ["visible"] = all.Count(i => i.State == "visible"),
            ["hidden"] = all.Count(i => i.State == "hidden"), ["outside"] = all.Count(i => i.State == "outside"),
            ["hashChecked"] = hashChecked
        };
        if (view.Mask) result["note"] = "MASK surfaces count as solid. Alpha cutouts are ignored.";

        int total = all.Count, matched = 0;
        List<object> rows = [];
        if (groups)
        {
            total = all.Select(i => (i.Entity, i.Name)).Distinct().Count();
            foreach (var group in all.Where(Matches).GroupBy(i => (i.Entity, i.Name)))
            {
                if (matched++ < from || rows.Count >= limit) continue;
                RectangleF? screen = null;
                foreach (var item in group)
                    if (item.Screen is { } box) screen = screen is { } old ? RectangleF.Union(old, box) : box;
                rows.Add(new
                {
                    group.Key.Entity, group.Key.Name, count = group.Count(), pixels = group.Sum(i => i.Pixels),
                    screen = screen is { } bounds ? FrameQuery.Box(bounds) : null
                });
            }
        }
        else
        {
            foreach (var item in all.Where(Matches))
            {
                if (matched++ < from || rows.Count >= limit) continue;
                rows.Add(Describe(item, camera.Position, detail));
            }
        }
        int remaining = Math.Max(0, matched - from - rows.Count);
        result["total"] = total;
        result["matched"] = matched;
        result["from"] = from;
        result["limit"] = limit;
        result["remaining"] = remaining;
        result["next"] = remaining > 0 ? $"--from {from + rows.Count} --limit {limit}" : null;
        if (at.HasValue) result["at"] = rows.FirstOrDefault();
        else result[groups ? "groups" : "objects"] = rows;
        return result;
    }

    private static double Round(float value) => Math.Round((double)value, 3) + 0d;
    private static double[] Vector(Vector3 v) => [Round(v.X), Round(v.Y), Round(v.Z)];

    private static object Describe(Item item, Vector3 eye, bool detail)
    {
        var b = item.Bounds;
        var row = new Dictionary<string, object?>
        {
            ["index"] = item.Index, ["kind"] = item.Model == null ? "mesh" : "model",
            ["triangles"] = item.Triangles, ["world"] = new { min = Vector(b.Min), max = Vector(b.Max) },
            ["screen"] = item.Screen is { } box ? FrameQuery.Box(box) : null,
            ["distance"] = Round(Vector3.Distance(eye, (b.Min + b.Max) * .5f)),
            ["pixels"] = item.Pixels, ["state"] = item.State
        };
        if (item.Model != null) row["model"] = item.Model;
        if (item.Entity != null) row["entity"] = item.Entity;
        if (item.Name != null) row["name"] = item.Name;
        if (detail)
        {
            row["color"] = item.Color is int rgb ? $"#{rgb:X6}" : null;
            row["doubleSided"] = item.DoubleSided;
            row["lit"] = item.Lit;
            var m = item.Transform;
            row["transform"] = new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
                m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }.Select(Round);
        }
        return row;
    }
}
