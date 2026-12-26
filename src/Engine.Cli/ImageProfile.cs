using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>One set of validated pixels per launch, shared across renderers and game restarts.</summary>
public sealed class ImageProfile(string manifest)
{
    private readonly Lazy<SpriteImages> images = new(() => new ImageFiles().Read(manifest));

    public SpriteImages Load() => images.Value;

    internal object Query(Dictionary<string, string> options)
    {
        var entries = Load().Entries;
        if (options.TryGetValue("--name", out var name))
        {
            var match = entries.FirstOrDefault(sheet => sheet.Name == name)
                ?? throw new KeyNotFoundException($"Unknown image '{name}'.");
            entries = [match];
        }
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");
        var page = entries.Skip(from).Take(limit).Select(s =>
            new { s.Name, s.File, s.Pixels.Width, s.Pixels.Height, s.Regions, s.Sha256 }).ToArray();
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
    }

    internal static JsonNode Schema() => JsonNode.Parse("""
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
}
