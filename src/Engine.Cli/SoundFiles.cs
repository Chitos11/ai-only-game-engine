using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Engine.Cli;

internal sealed record SoundError(string Path, string Message);
internal sealed class SoundManifestException(int count, IReadOnlyList<SoundError> errors)
    : Exception($"{errors[0].Path}: {errors[0].Message}")
{
    public int ErrorCount => count;
    public IReadOnlyList<SoundError> Errors => errors;
}

internal sealed record SoundAsset(AudioFile Source, float Volume, bool Loop, long LoopStart, int FadeFrames);

// Keep the file dictionary used by legacy window hosts.
internal sealed class SoundAssets(Dictionary<string, SoundAsset> effects, Dictionary<string, SoundAsset> music)
    : ReadOnlyDictionary<string, string>(effects.ToDictionary(p => p.Key, p => p.Value.Source.Path))
{
    public IReadOnlyDictionary<string, SoundAsset> Effects => effects;
    public IReadOnlyDictionary<string, SoundAsset> Music => music;
}

internal static class SoundFiles
{
    internal const string Description = "Counts are playback requests. They cannot tell whether sound was audible, " +
        "muted, interrupted by a later sound or sent to a missing device.";

    public static JsonObject Schema(IReadOnlyList<string> names)
    {
        JsonObject Clip(bool track)
        {
            var properties = new JsonObject
            {
                ["file"] = new JsonObject { ["type"] = "string", ["description"] = track
                    ? "Relative PCM WAV or Ogg Vorbis path." : "Relative PCM WAV path." },
                ["volume"] = new JsonObject { ["type"] = "number", ["minimum"] = 0, ["maximum"] = 1 }
            };
            if (track)
            {
                properties["loop"] = new JsonObject { ["type"] = "boolean" };
                properties["loopStart"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0,
                    ["description"] = "Zero-based frame in the source sample rate." };
                properties["fadeMs"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 60000 };
            }
            return new JsonObject { ["type"] = "object", ["required"] = new JsonArray("file"),
                ["additionalProperties"] = false, ["properties"] = properties };
        }
        var files = new JsonObject();
        foreach (string name in names)
            files[name] = new JsonObject { ["oneOf"] = new JsonArray(
                new JsonObject { ["type"] = "string", ["description"] = "Case-sensitive relative path to a PCM WAV." },
                Clip(false)) };
        return new JsonObject
        {
            ["description"] = Description,
            ["type"] = "object", ["additionalProperties"] = false,
            ["required"] = new JsonArray("format", "sounds"),
            ["properties"] = new JsonObject
            {
                ["format"] = new JsonObject { ["const"] = 1 },
                ["sounds"] = new JsonObject
                {
                    ["type"] = "object", ["additionalProperties"] = false,
                    ["required"] = new JsonArray(names.Select(n => (JsonNode)n).ToArray()),
                    ["properties"] = files
                },
                ["music"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = Clip(true) }
            }
        };
    }

    public static SoundAssets Load(string file, IReadOnlyList<string> names,
        Action<string, string, string, string?>? inspect = null)
    {
        using var document = Open(file);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("$: Expected a sound manifest.");
        int count = 0;
        List<SoundError> errors = [];
        var directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Dictionary<string, SoundAsset> effects = [], music = [];
        HashSet<string> fields = [];
        foreach (var property in root.EnumerateObject())
        {
            string key = property.Name;
            if (!fields.Add(key)) Error("$." + key, "Duplicate field.");
            else if (key == "format")
            {
                if (property.Value.ValueKind != JsonValueKind.Number || !property.Value.TryGetInt32(out int n) || n != 1)
                    Error("$.format", "Expected 1.");
            }
            else if (key is "music" or "sounds") ReadGroup(property, key == "music");
            else Error("$." + key, "Unknown field.");
        }
        if (!fields.Contains("format")) Error("$.format", "Expected 1.");
        if (!fields.Contains("sounds")) Error("$.sounds", "Expected an object.");
        if (count != 0) throw new SoundManifestException(count, errors);
        return new(effects, music);

        void Error(string path, string message)
        {
            if (++count <= 20) errors.Add(new(path, message));
        }

        void ReadGroup(JsonProperty group, bool track)
        {
            string prefix = "$." + group.Name;
            if (group.Value.ValueKind != JsonValueKind.Object) { Error(prefix, "Expected an object."); return; }
            HashSet<string> seen = [];
            foreach (var item in group.Value.EnumerateObject())
            {
                string path = prefix + "." + item.Name;
                if (!seen.Add(item.Name) || string.IsNullOrWhiteSpace(item.Name) || !track && !names.Contains(item.Name))
                {
                    Error(path, "Unknown or duplicate sound.");
                    continue;
                }
                var value = item.Value;
                string? relative = null;
                float volume = 1;
                long start = 0;
                int fade = 0;
                bool loop = false;
                bool shorthand = !track && value.ValueKind == JsonValueKind.String;
                if (shorthand) relative = value.GetString();
                else if (value.ValueKind == JsonValueKind.Object)
                {
                    HashSet<string> keys = [];
                    foreach (var field in value.EnumerateObject())
                    {
                        var at = path + "." + field.Name;
                        var v = field.Value;
                        if (!keys.Add(field.Name)) { Error(at, "Duplicate field."); continue; }
                        switch (field.Name)
                        {
                            case "file":
                                if (v.ValueKind == JsonValueKind.String) relative = v.GetString();
                                break;
                            case "volume":
                                if (v.ValueKind != JsonValueKind.Number || !v.TryGetDouble(out double gain) || gain is < 0 or > 1)
                                    Error(at, "Expected a volume from 0 to 1.");
                                else volume = (float)gain;
                                break;
                            case "loop" when track:
                                if (v.ValueKind is JsonValueKind.True or JsonValueKind.False) loop = v.GetBoolean();
                                else Error(at, "Expected true or false.");
                                break;
                            case "loopStart" when track:
                                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out start) || start < 0)
                                    Error(at, "Expected a non-negative source frame.");
                                break;
                            case "fadeMs" when track:
                                if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out fade) || fade is < 0 or > 60000)
                                    Error(at, "Expected 0 to 60000 milliseconds.");
                                break;
                            default: Error(at, "Unknown field."); break;
                        }
                    }
                }
                else { Error(path, "Expected a sound definition."); continue; }
                string location = shorthand ? path : path + ".file";
                if (string.IsNullOrWhiteSpace(relative)) { Error(location, "Expected a relative file path."); continue; }
                string? problem = null;
                try
                {
                    var full = AssetPath.Resolve(directory, relative, "Sound", track ? "Music" : "WAV");
                    var source = AudioFile.Open(full, track);
                    if (!track && source.Frames > 600L * source.Rate)
                        Error(location, "Use streaming music for effects over ten minutes.");
                    if (start >= source.Frames) Error(path + ".loopStart", "Loop start must be within the file.");
                    (track ? music : effects).Add(item.Name, new(source, volume, loop, start, fade * 48));
                }
                catch (InvalidDataException ex) { problem = ex.Message; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    problem = "Missing or unreadable audio file.";
                }
                if (inspect != null) inspect(track ? "music" : "sound", item.Name, relative, problem);
                else if (problem != null) Error(location, problem);
            }
            if (!track)
                foreach (string name in names)
                    if (!seen.Contains(name)) Error(prefix + "." + name, "Required sound is missing.");
        }
    }

    private static JsonDocument Open(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            return JsonDocument.Parse(stream);
        }
        catch (JsonException ex) { throw new InvalidDataException("$: Invalid sound manifest JSON.", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException("$: Missing or unreadable sound manifest.", ex);
        }
    }
}
