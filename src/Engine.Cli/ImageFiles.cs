using System.Security.Cryptography;
using System.Text.Json;
using Engine.Core;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed class ImageManifestException(int total, IReadOnlyList<SceneError> errors) :
    Exception($"{errors[0].Path}: {errors[0].Message} ({total} image error(s))")
{
    public int ErrorCount => total;
    public IReadOnlyList<SceneError> Errors => errors;
}

internal sealed class ImageFiles
{
    private readonly List<SceneError> errors = [];
    private int count;

    private void Error(string path, string message, string[]? allowed = null)
    {
        if (++count <= 20) errors.Add(new(path, message, Allowed: allowed));
    }

    private static string Named(string path, string name) =>
        path + "['" + name.Replace("\\", "\\\\").Replace("'", "\\'") + "']";

    private bool Object(JsonElement value, string path, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            Error(path, "Expected an object.");
            return false;
        }
        HashSet<string> seen = [];
        foreach (var item in value.EnumerateObject())
        {
            string key = item.Name;
            if (!seen.Add(key)) Error(path + "." + key, "Duplicate field.", fields);
            else if (!fields.Contains(key)) Error(path + "." + key, "Unknown field.", fields);
        }
        return true;
    }

    private IEnumerable<(string Name, JsonElement Value, string Path)> Entries(JsonElement value, string path)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            Error(path, "Expected an object.");
            yield break;
        }
        HashSet<string> seen = [];
        foreach (var item in value.EnumerateObject())
        {
            string name = item.Name, at = Named(path, name);
            if (!seen.Add(name)) Error(at, "Duplicate name.");
            if (string.IsNullOrWhiteSpace(name) || name.Contains('/')) Error(at, "Use a nonblank name without '/'.");
            yield return (name, item.Value, at);
        }
    }

    private Dictionary<string, ImageRegion> Regions(JsonElement regions, string path, PngImage? image)
    {
        Dictionary<string, ImageRegion> result = [];
        foreach (var (name, value, at) in Entries(regions, path))
        {
            if (!Object(value, at, "x", "y", "width", "height")) continue;

            int Number(string key, int min)
            {
                if (value.TryGetProperty(key, out var field) && field.ValueKind == JsonValueKind.Number &&
                    field.TryGetInt32(out int n) && n >= min) return n;
                Error(at + "." + key, $"Expected an integer of at least {min}.");
                return -1;
            }

            int x = Number("x", 0), y = Number("y", 0), w = Number("width", 1), h = Number("height", 1);
            if (image != null)
            {
                if (x >= image.Width) Error(at + ".x", "Origin outside image.");
                else if (x >= 0 && w > image.Width - x) Error(at + ".width", "Region exceeds image width.");
                if (y >= image.Height) Error(at + ".y", "Origin outside image.");
                else if (y >= 0 && h > image.Height - y) Error(at + ".height", "Region exceeds image height.");
            }
            result[name] = new(x, y, w, h);
        }
        return result;
    }

    private static bool Unreadable(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

    public SpriteImages Read(string manifest)
    {
        List<SpriteImage> entries = [];
        try
        {
            string full = Path.GetFullPath(manifest), directory = Path.GetDirectoryName(full)!;
            string list = AssetPath.Resolve(directory, Path.GetFileName(full), "Image", "JSON");
            using var stream = File.OpenRead(list);
            using var doc = JsonDocument.Parse(stream);
            if (Object(doc.RootElement, "$", "format", "images"))
                ReadEntries(doc.RootElement, directory, entries);
        }
        catch (InvalidDataException e) { Error("$", e.Message); }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { Error("$", "Invalid image manifest JSON."); }
        catch (Exception e) when (Unreadable(e)) { Error("$", "Missing or unreadable image manifest."); }
        if (count > 0) throw new ImageManifestException(count, errors);
        return new(entries);
    }

    private void ReadEntries(JsonElement root, string directory, List<SpriteImage> entries)
    {
        if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number ||
            !format.TryGetInt32(out int version) || version != 1)
            Error("$.format", "Expected 1.");
        root.TryGetProperty("images", out var images);
        foreach (var (name, value, path) in Entries(images, "$.images"))
        {
            if (!Object(value, path, "file", "regions")) continue;
            string? file = value.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            string at = path + ".file";
            PngImage? pixels = null;
            string hash = "";
            if (string.IsNullOrWhiteSpace(file)) Error(at, "Expected a relative PNG path.");
            else
            {
                try
                {
                    string full = AssetPath.Resolve(directory, file, "Image", "PNG");
                    using var input = File.OpenRead(full);
                    pixels = PngImage.Read(input);
                    input.Position = 0;
                    hash = Convert.ToHexStringLower(SHA256.HashData(input));
                }
                catch (InvalidDataException e) { Error(at, e.Message); }
                catch (Exception e) when (Unreadable(e)) { Error(at, "Missing or unreadable PNG file."); }
            }
            var regions = value.TryGetProperty("regions", out var r) ? Regions(r, path + ".regions", pixels) : [];
            if (pixels != null && count == 0) entries.Add(new(name, file!, hash, pixels, regions));
        }
    }
}
