using System.Globalization;
using System.Text.Json;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed partial class ImageFiles
{
    private const int MaxFramesPerSheet = 65_536;

    private int Integer(JsonElement obj, string path, string key, int minimum = 1)
    {
        if (obj.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
            field.TryGetInt32(out int n) && n >= minimum) return n;
        Error(path + "." + key, $"Expected an integer of at least {minimum}.");
        return -1;
    }

    private ImageGrid? Grid(JsonElement value, string imagePath, PngImage? pixels, Dictionary<string, ImageRegion> regions)
    {
        string path = imagePath + ".grid";
        if (!Object(value, path, "width", "height")) return null;
        int w = Integer(value, path, "width"), h = Integer(value, path, "height");
        if (pixels == null || w < 1 || h < 1) return null;
        if (pixels.Width % w != 0) Error(path + ".width", "Cell width must divide image width.");
        if (pixels.Height % h != 0) Error(path + ".height", "Cell height must divide image height.");
        if (pixels.Width % w != 0 || pixels.Height % h != 0) return null;
        var grid = new ImageGrid(w, h, pixels.Width / w, pixels.Height / h);
        if (grid.Count > ImageGrid.MaxCells)
        {
            Error(path, $"Use at most {ImageGrid.MaxCells} cells.");
            return null;
        }
        for (int i = 0; i < grid.Count; i++)
        {
            string name = i.ToString(CultureInfo.InvariantCulture);
            if (!regions.TryAdd(name, grid.Cell(i)))
                Error(Named(imagePath + ".regions", name), "Region name conflicts with a grid cell.");
        }
        return grid;
    }

    private Dictionary<string, ImageClip> Clips(JsonElement value, string path, ImageGrid? grid,
        Dictionary<string, ImageRegion> regions)
    {
        Dictionary<string, ImageClip> result = [];
        int remaining = MaxFramesPerSheet;
        foreach (var (name, clip, at) in Entries(value, path))
        {
            int before = count;
            if (regions.ContainsKey(name)) Error(at, "Clip name conflicts with a region or grid cell.");
            if (!Object(clip, at, "fps", "loop", "frames")) continue;
            int fps = Integer(clip, at, "fps");
            if (!clip.TryGetProperty("loop", out var loop) || loop.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                Error(at + ".loop", "Expected true or false.");
            if (!clip.TryGetProperty("frames", out var frames) || frames.ValueKind != JsonValueKind.Array ||
                frames.GetArrayLength() == 0)
            {
                Error(at + ".frames", "Expected a nonempty array of frames.");
                continue;
            }
            List<(string, ImageRegion, int)> items = [];
            void Add(string? region, int duration, string field)
            {
                if (region == null || !regions.TryGetValue(region, out var source))
                {
                    if (count < 20)
                        Error(field, "Expected a region on this image.", ImageError.Suggestions(region ?? "", regions.Keys), regions.Count);
                    else count++;
                    return;
                }
                items.Add((region, source, duration));
                remaining--;
            }
            int i = 0;
            foreach (var frame in frames.EnumerateArray())
            {
                string field = $"{at}.frames[{i++}]";
                if (remaining == 0)
                {
                    Error(field, $"Use at most {MaxFramesPerSheet} expanded frames per image.");
                    break;
                }
                if (frame.ValueKind == JsonValueKind.String)
                {
                    Add(frame.GetString(), 1, field);
                    continue;
                }
                if (frame.ValueKind != JsonValueKind.Object)
                {
                    Error(field, "Expected a region name, a region with duration, or a grid range.");
                    continue;
                }
                int duration = frame.TryGetProperty("duration", out _) ? Integer(frame, field, "duration") : 1;
                if (frame.TryGetProperty("region", out var region))
                {
                    Object(frame, field, "region", "duration");
                    Add(region.ValueKind == JsonValueKind.String ? region.GetString() : null, duration, field + ".region");
                    continue;
                }
                Object(frame, field, "from", "to", "duration");
                int from = Integer(frame, field, "from", 0), to = Integer(frame, field, "to", 0);
                if (grid == null) Error(field, "A range requires a grid on this image.");
                else if (from >= grid.Count) Error(field + ".from", $"Expected 0 through {grid.Count - 1}.");
                else if (from >= 0 && to >= 0)
                {
                    if (to < from || to >= grid.Count) Error(field + ".to", $"Expected {from} through {grid.Count - 1}.");
                    else if (to - from + 1 > remaining) Error(field, $"Use at most {MaxFramesPerSheet} expanded frames per image.");
                    else for (int index = from; index <= to; index++)
                        Add(index.ToString(CultureInfo.InvariantCulture), duration, field);
                }
            }
            if (count == before) result[name] = new(fps, loop.GetBoolean(), items);
        }
        return result;
    }
}
