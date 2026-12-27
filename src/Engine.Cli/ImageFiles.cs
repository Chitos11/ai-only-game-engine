using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed record ImageError(string Path, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Allowed = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? AllowedCount = null)
{
    public static string[] Suggestions(string name, IEnumerable<string> names) =>
        names.OrderBy(key => Distance(name, key)).Take(20).ToArray();

    // Bound the edit-distance table even for a malformed, exceptionally long name.
    private static int Distance(string name, string key)
    {
        if (name == key) return 0;
        if (name.Length > 64 || key.Length > 64) return Math.Max(name.Length, key.Length);
        Span<int> row = stackalloc int[key.Length + 1];
        for (int j = 0; j <= key.Length; j++) row[j] = j;
        for (int i = 0; i < name.Length; i++)
        {
            int diagonal = row[0]++;
            for (int j = 0; j < key.Length; j++)
            {
                int above = row[j + 1];
                int cost = char.ToUpperInvariant(name[i]) == char.ToUpperInvariant(key[j]) ? 0 : 1;
                row[j + 1] = Math.Min(diagonal + cost, Math.Min(row[j], above) + 1);
                diagonal = above;
            }
        }
        return row[^1];
    }
}

internal sealed class ImageManifestException(int total, IReadOnlyList<ImageError> errors) :
    Exception($"{errors[0].Path}: {errors[0].Message} ({total} image error(s))")
{
    public int ErrorCount => total;
    public IReadOnlyList<ImageError> Errors => errors;
}

internal sealed partial class ImageFiles
{
    // An inventory isolates bad files. A normal load still aggregates every error in the manifest.
    internal sealed record Sheet(string Name, string? File, IEnumerable<string> Regions,
        IEnumerable<string> Clips, string? Error);
    internal Action<Sheet>? Inspect { get; init; }
    internal Func<string, string, (PngImage Pixels, string Hash)>? ReadPng { get; init; }

    private readonly List<ImageError> errors = [];
    private int count;

    private void Error(string path, string message, string[]? allowed = null, int? allowedCount = null)
    {
        if (++count <= 20) errors.Add(new(path, message, allowed, allowedCount));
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

            int x = Integer(value, at, "x", 0), y = Integer(value, at, "y", 0);
            int w = Integer(value, at, "width"), h = Integer(value, at, "height");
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

    public SpriteImages Read(string manifest, byte[]? contents = null)
    {
        List<SpriteImage> entries = [];
        try
        {
            string full = Path.GetFullPath(manifest), directory = Path.GetDirectoryName(full)!;
            string list = AssetPath.Resolve(directory, Path.GetFileName(full), "Image", "JSON");
            using Stream stream = contents == null ? File.OpenRead(list) : new MemoryStream(contents, writable: false);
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
            if (!Object(value, path, "file", "regions", "grid", "clips")) continue;
            var reader = Inspect == null ? this : new ImageFiles();
            reader.ReadSheet(name, value, path, directory, entries, Inspect);
        }
    }

    private void ReadSheet(string name, JsonElement value, string path, string directory,
        List<SpriteImage> entries, Action<Sheet>? inspect)
    {
        string? file = value.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        string at = path + ".file";
        PngImage? pixels = null;
        string hash = "";
        if (string.IsNullOrWhiteSpace(file)) Error(at, "Expected a relative PNG path.");
        else
        {
            try
            {
                if (ReadPng != null) (pixels, hash) = ReadPng(directory, file);
                else
                {
                    string full = AssetPath.Resolve(directory, file, "Image", "PNG");
                    using var input = File.OpenRead(full);
                    pixels = PngImage.Read(input);
                    if (inspect == null)
                    {
                        input.Position = 0;
                        hash = Convert.ToHexStringLower(SHA256.HashData(input));
                    }
                }
            }
            catch (InvalidDataException e) { Error(at, e.Message); }
            catch (Exception e) when (Unreadable(e)) { Error(at, "Missing or unreadable PNG file."); }
        }
        var regions = value.TryGetProperty("regions", out var r) ? Regions(r, path + ".regions", pixels) : [];
        var grid = value.TryGetProperty("grid", out var g) ? Grid(g, path, pixels, regions) : null;
        var clips = value.TryGetProperty("clips", out var c) ? Clips(c, path + ".clips", grid, regions) : [];
        if (inspect != null) inspect(new(name, file, regions.Keys, clips.Keys, errors.FirstOrDefault()?.Message));
        else if (pixels != null && count == 0)
            entries.Add(new(name, file!, hash, pixels, regions) { Grid = grid, Clips = clips });
    }
}
