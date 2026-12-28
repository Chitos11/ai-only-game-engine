using System.Globalization;
using System.Text;
using System.Text.Json;
using Engine.Rendering;

namespace Engine.Cli;

internal sealed class ParticleManifestException(int total, IReadOnlyList<ImageError> errors) :
    Exception($"{errors[0].Path}: {errors[0].Message} ({total} particle error(s))")
{
    public int ErrorCount => total;
    public IReadOnlyList<ImageError> Errors => errors;
}

/// <summary>Parse an entire revision before exposing any of its effects.</summary>
internal sealed class ParticleFiles(SpriteImages? images)
{
    internal static readonly string[] Fields = ["count", "life", "interval", "shape", "width", "height", "radius",
        "angle", "speed", "gravity", "drag", "startSize", "endSize", "startColor", "endColor", "sizeCurve",
        "colorCurve", "rotation", "spin", "region", "clip", "solid"];
    internal static readonly string[] Curves = Enum.GetNames<Ease>().Select(JsonNamingPolicy.CamelCase.ConvertName).ToArray();
    private readonly List<ImageError> errors = [];
    private int total;

    private void Error(string path, string message, string[]? allowed = null, int? count = null)
    {
        if (++total <= 20) errors.Add(new(path, message, allowed, count));
    }

    private bool FieldsOf(JsonElement node, string path, string[] names)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            Error(path, "Expected an object.");
            return false;
        }
        HashSet<string> seen = [];
        foreach (var field in node.EnumerateObject())
        {
            if (!seen.Add(field.Name)) Error(path + "." + field.Name, "Duplicate field.");
            else if (!names.Contains(field.Name)) Error(path + "." + field.Name, "Unknown field.", names);
        }
        return true;
    }

    public static ParticleCatalog Read(string path, SpriteImages? images)
    {
        string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string file = AssetPath.Resolve(directory, Path.GetFileName(path), "Particle", "JSON");
        return Parse(File.ReadAllBytes(file), images);
    }

    public static ParticleCatalog Parse(byte[] bytes, SpriteImages? images = null)
    {
        var reader = new ParticleFiles(images);
        try
        {
            int offset = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? 3 : 0;
            using var doc = JsonDocument.Parse(bytes.AsMemory(offset));
            return reader.Catalog(doc.RootElement);
        }
        catch (JsonException ex)
        {
            throw new ParticleManifestException(1, [new(ex.Path ?? "$", ex.Message)]);
        }
    }

    private ParticleCatalog Catalog(JsonElement root)
    {
        Dictionary<string, ParticleEffect> items = new(StringComparer.Ordinal);
        if (FieldsOf(root, "$", ["format", "effects"]))
        {
            if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number
                || !format.TryGetInt32(out int version) || version != 1) Error("$.format", "Expected version 1.");
            if (!root.TryGetProperty("effects", out var effects) || effects.ValueKind != JsonValueKind.Object)
                Error("$.effects", "Expected an object keyed by effect name.");
            else foreach (var field in effects.EnumerateObject())
            {
                string name = field.Name;
                string path = "$.effects['" + name.Replace("\\", "\\\\").Replace("'", "\\'") + "']";
                if (string.IsNullOrWhiteSpace(name) || name.Contains('/')) Error(path, "Use a nonblank name without '/'.");
                if (FieldsOf(field.Value, path, Fields) && !items.TryAdd(name, Effect(field.Value, name, path)))
                    Error(path, "Duplicate name.");
            }
        }
        if (total != 0) throw new ParticleManifestException(total, errors);
        return new(items);
    }

    private ParticleEffect Effect(JsonElement node, string name, string path)
    {
        bool Has(string key) => node.TryGetProperty(key, out _);

        ParticleRange Number(string key, int min, int max, int fallback = 0, bool whole = false,
            bool range = false, bool required = false)
        {
            bool Scalar(JsonElement v, out double n)
            {
                n = 0;
                return v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out n) && n >= min && n <= max
                    && (!whole || v.TryGetInt32(out _));
            }
            if (node.TryGetProperty(key, out var value))
            {
                if (Scalar(value, out var n)) return new(n, n);
                if (range && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2
                    && Scalar(value[0], out var a) && Scalar(value[1], out var b) && a <= b)
                    return new(a, b);
                Error(path + "." + key, $"Expected {(whole ? "an integer" : "a number")} in [{min},{max}]"
                    + (range ? " or an ordered [min,max] in that range." : "."));
            }
            else if (required) Error(path + "." + key, "Required field.");
            return new(fallback, fallback);
        }

        string Text(string key, string fallback, params string[] choices)
        {
            if (!node.TryGetProperty(key, out var value)) return fallback;
            if (value.ValueKind == JsonValueKind.String && value.GetString() is string text &&
                !string.IsNullOrWhiteSpace(text) && (choices.Length == 0 || choices.Contains(text))) return text;
            Error(path + "." + key, choices.Length == 0 ? "Expected a nonblank name." : "Unknown value.", choices);
            return fallback;
        }

        Rgba Color(string key, Rgba fallback)
        {
            if (!node.TryGetProperty(key, out var field)) return fallback;
            if (field.ValueKind == JsonValueKind.String && field.GetString() is { Length: 9 } s && s[0] == '#' &&
                uint.TryParse(s.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgba))
                return new((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8), (byte)rgba);
            Error(path + "." + key, "Expected #RRGGBBAA.");
            return fallback;
        }

        string? Sprite(string key)
        {
            if (!Has(key)) return null;
            string id = Text(key, "");
            if (id.Length == 0) return null;
            if (images == null) Error(path + "." + key, $"No image manifest for '{id}'.");
            else try
            {
                if (key == "clip") images.GetClip(id);
                else images.Resolve(id, null, 0, null);
            }
            catch (SpriteImageException ex)
            {
                Error(path + "." + key, $"Unknown {key} '{id}'.", ImageError.Suggestions(id, ex.Allowed), ex.Allowed.Count);
            }
            return id;
        }

        Ease Curve(string key) => (Ease)Array.IndexOf(Curves, Text(key, "linear", Curves));
        const int limit = ParticleEffect.Limit;
        int count = (int)Number("count", 1, limit, 1, whole: true, required: true).Min;
        var life = Number("life", 1, 1_000_000, 1, whole: true, range: true, required: true);
        int interval = (int)Number("interval", 1, 1_000_000, whole: true).Min;
        if (interval > 0 && count * (1L + ((int)life.Max - 1) / interval) > limit)
            Error(path + ".count", $"At most {limit} live pieces including overlapping generations.");

        string shape = Text("shape", "point", "point", "box", "circle");
        double radius = Number("radius", 1, 100000, required: shape == "circle").Min;
        double width = Number("width", 1, 100000, required: shape == "box").Min;
        double height = Number("height", 1, 100000, required: shape == "box").Min;
        if (shape != "circle" && Has("radius")) Error(path + ".radius", "Only used with circle.");
        if (shape != "box" && Has("width")) Error(path + ".width", "Only used with box.");
        if (shape != "box" && Has("height")) Error(path + ".height", "Only used with box.");
        string solid = Text("solid", "rectangle", "rectangle", "ellipse");
        string? region = Sprite("region"), clip = Sprite("clip");
        if (Has("region") && Has("clip") || Has("solid") && (Has("clip") || Has("region")))
            Error(path, "Choose just one of solid, region, clip.");
        Rgba color = Color("startColor", new(255, 255, 255));
        var size = Number("startSize", 0, 100000, 1, range: true);
        return new(name, count, life, interval)
        {
            Radius = radius, Width = width, Height = height,
            Kind = region != null || clip != null ? Shape.Sprite : solid == "ellipse" ? Shape.Ellipse : Shape.Rectangle,
            Region = region, Clip = clip,
            Speed = Number("speed", 0, 100000, range: true), Angle = Number("angle", -36000, 36000, range: true),
            Spin = Number("spin", -36000, 36000, range: true), Rotation = Number("rotation", -36000, 36000, range: true),
            Drag = Number("drag", 0, 100000).Min, Gravity = Number("gravity", -100000, 100000).Min,
            StartSize = size, EndSize = Has("endSize") ? Number("endSize", 0, 100000, range: true) : null,
            StartColor = color, EndColor = Color("endColor", color),
            SizeCurve = Curve("sizeCurve"), ColorCurve = Curve("colorCurve")
        };
    }
}
