using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>One set of validated pixels per launch, shared across renderers and game restarts.</summary>
public sealed class ImageProfile(string manifest)
{
    private readonly Lazy<SpriteImages> images = new(() => new ImageFiles().Read(manifest));

    public SpriteImages Load() => images.Value;

    // Keep discovery for older projects byte-compatible. Help must not decode textures or require a valid PNG.
    internal bool UsesAnimationFields()
    {
        try
        {
            string full = Path.GetFullPath(manifest);
            using var stream = File.OpenRead(AssetPath.Resolve(Path.GetDirectoryName(full)!, Path.GetFileName(full), "Image", "JSON"));
            using var doc = JsonDocument.Parse(stream);
            return doc.RootElement.TryGetProperty("images", out var sheets) &&
                sheets.EnumerateObject().Any(s => s.Value.ValueKind == JsonValueKind.Object &&
                    (s.Value.TryGetProperty("grid", out _) || s.Value.TryGetProperty("clips", out _)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or JsonException or NotSupportedException) { return false; }
    }

    internal object Query(Dictionary<string, string> options, Func<int> tickRate)
    {
        var entries = Load().Entries;
        bool detail = options.TryGetValue("--clip", out var selected);
        if (detail && !options.ContainsKey("--name"))
            throw new ArgumentException("Use images --name hero --clip run.");
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");
        if (options.TryGetValue("--name", out var name))
        {
            var match = entries.FirstOrDefault(sheet => sheet.Name == name);
            if (match == null)
            {
                if (detail || entries.Any(s => s.Grid != null || s.Clips.Count > 0))
                    throw Unknown("--name", name, entries.Select(s => s.Name), entries.Count);
                throw new KeyNotFoundException($"Unknown image '{name}'.");
            }
            if (detail)
            {
                if (!match.Clips.TryGetValue(selected!, out var clip))
                    throw Unknown("--clip", selected!, match.Clips.Keys, match.Clips.Count);
                int rate = tickRate();
                int take = options.ContainsKey("--limit") ? limit : clip.Count;
                var frames = Enumerable.Range(0, clip.Count).Skip(from).Take(take).Select(index =>
                {
                    var frame = clip[index];
                    var startTick = clip.StartTick(index, rate);
                    return new { index, frame.Region, frame.Source, frame.Duration, frame.StartUnits,
                        startTick, skipped = startTick == clip.StartTick(index + 1, rate) };
                }).ToArray();
                return new
                {
                    ok = true, name, clip = selected, clip.Fps, clip.Loop, tickRate = rate,
                    clip.LengthUnits, lengthTicks = clip.StartTick(clip.Count, rate),
                    total = clip.Count, from, remaining = Math.Max(0, clip.Count - from - frames.Length), frames
                };
            }
            entries = [match];
        }
        var page = entries.Skip(from).Take(limit).Select(Summary).ToArray();
        int total = entries.Count, remaining = Math.Max(0, total - from - page.Length);
        return new
        {
            ok = true, total, from, limit, remaining,
            next = remaining > 0 ? $"--from {from + page.Length} --limit {limit}" : null, images = page
        };

        int Number(string key, int fallback)
        {
            if (!options.TryGetValue(key, out var text)) return fallback;
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int number)) return number;
            throw new ArgumentException($"{key} must be a non-negative integer.");
        }

        static ImageManifestException Unknown(string field, string key, IEnumerable<string> names, int count) =>
            new(1, [new(field, $"Unknown name '{key}'.", ImageError.Suggestions(key, names), count)]);
    }

    private static object Summary(SpriteImage s)
    {
        if (s.Grid == null && s.Clips.Count == 0)
            return new { s.Name, s.File, s.Pixels.Width, s.Pixels.Height, s.Regions, s.Sha256 };
        var regions = s.Regions.Where(r => s.Grid?.IsCell(r.Key) != true).ToDictionary();
        var clips = s.Clips.ToDictionary(p => p.Key, p =>
            new { p.Value.Fps, p.Value.Loop, p.Value.Count, p.Value.LengthUnits });
        return new { s.Name, s.File, s.Pixels.Width, s.Pixels.Height, regions, s.Sha256, s.Grid, clips };
    }

    internal static JsonNode Schema(bool animation)
    {
        var schema = JsonNode.Parse("""
        {
          "type":"object","required":["format","images"],"additionalProperties":false,
          "properties":{
            "format":{"const":1},
            "images":{
              "type":"object","propertyNames":{"pattern":"^[^/]*[^/\\s][^/]*$"},
              "additionalProperties":{
                "type":"object","required":["file"],"additionalProperties":false,
                "properties":{
                  "file":{"type":"string","pattern":"\\S","description":"Case-sensitive relative PNG path."},
                  "regions":{
                    "type":"object","propertyNames":{"pattern":"^[^/]*[^/\\s][^/]*$"},
                    "additionalProperties":{
                      "type":"object","required":["x","y","width","height"],"additionalProperties":false,
                      "properties":{
                        "x":{"type":"integer","minimum":0},"y":{"type":"integer","minimum":0},
                        "width":{"type":"integer","minimum":1},"height":{"type":"integer","minimum":1}
                      }
                    }
                  }
                }
              }
            }
          }
        }
        """)!;
        if (!animation) return schema;
        var fields = schema["properties"]!["images"]!["additionalProperties"]!["properties"]!;
        fields["grid"] = JsonNode.Parse("""
            {"type":"object","additionalProperties":false,"required":["width","height"],
             "properties":{"width":{"type":"integer","minimum":1},"height":{"type":"integer","minimum":1}}}
            """);
        fields["clips"] = JsonNode.Parse("""
            {"type":"object","propertyNames":{"pattern":"^[^/]*[^/\\s][^/]*$"},
             "additionalProperties":{"type":"object","additionalProperties":false,"required":["fps","loop","frames"],
              "properties":{"fps":{"type":"integer","minimum":1},"loop":{"type":"boolean"},
               "frames":{"type":"array","minItems":1,"items":{"oneOf":[
                {"type":"string","minLength":1},
                {"type":"object","additionalProperties":false,"required":["region"],
                 "properties":{"region":{"type":"string","minLength":1},"duration":{"type":"integer","minimum":1}}},
                {"type":"object","additionalProperties":false,"required":["from","to"],
                 "properties":{"from":{"type":"integer","minimum":0},"to":{"type":"integer","minimum":0},
                  "duration":{"type":"integer","minimum":1}}}
               ]}}}}}
            """);
        return schema;
    }
}
