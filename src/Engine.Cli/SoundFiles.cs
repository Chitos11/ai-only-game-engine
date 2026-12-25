using System.Text.Json;
using System.Text.Json.Nodes;

namespace Engine.Cli;

internal static class SoundFiles
{
    internal const string Description = "Counts are playback requests. They cannot tell whether sound was audible, " +
        "muted, interrupted by a later sound or sent to a missing device.";

    public static JsonObject Schema(IReadOnlyList<string> names)
    {
        var files = new JsonObject();
        foreach (string name in names)
            files[name] = new JsonObject { ["type"] = "string", ["description"] = "Case-sensitive relative path to a PCM WAV." };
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
                }
            }
        };
    }

    public static IReadOnlyDictionary<string, string> Load(string file, IReadOnlyList<string> names)
    {
        using var document = Open(file);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("$: Expected a sound manifest.");
        HashSet<string> fields = [];
        foreach (var property in root.EnumerateObject())
            if (property.Name is not ("format" or "sounds") || !fields.Add(property.Name))
                throw new InvalidDataException($"$.{property.Name}: Unknown or duplicate field.");
        if (!root.TryGetProperty("format", out var format) || format.ValueKind != JsonValueKind.Number ||
            !format.TryGetInt32(out int version) || version != 1)
            throw new InvalidDataException("$.format: Expected 1.");
        if (!root.TryGetProperty("sounds", out var sounds) || sounds.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("$.sounds: Expected an object.");

        var directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Dictionary<string, string> files = [];
        foreach (var item in sounds.EnumerateObject())
        {
            string path = "$.sounds." + item.Name;
            if (!names.Contains(item.Name) || files.ContainsKey(item.Name))
                throw new InvalidDataException($"{path}: Unknown or duplicate sound.");
            if (item.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(item.Value.GetString()))
                throw new InvalidDataException($"{path}: Expected a relative WAV path.");
            try
            {
                var full = Resolve(directory, item.Value.GetString()!);
                ValidateWave(full);
                files.Add(item.Name, full);
            }
            catch (InvalidDataException ex) { throw new InvalidDataException($"{path}: {ex.Message}", ex); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                throw new InvalidDataException($"{path}: Missing or unreadable WAV file.", ex);
            }
        }
        foreach (string name in names)
            if (!files.ContainsKey(name)) throw new InvalidDataException($"$.sounds.{name}: Required sound is missing.");
        return files;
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

    private static string Resolve(string directory, string relative)
    {
        string path = directory;
        foreach (string segment in relative.Replace('\\', '/').Split('/'))
        {
            if (segment == ".") continue;
            if (segment is "" or ".." || segment.Contains(':') || segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new InvalidDataException("Use a relative path inside the sound directory.");
            // A successful open on a case-insensitive volume does not verify the spelling on disk.
            if (!Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName).Contains(segment, StringComparer.Ordinal))
                throw new InvalidDataException("WAV path not found. Match file and directory names exactly, including case.");
            path = Path.Combine(path, segment);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Sound paths cannot traverse symbolic links.");
        }
        return path;
    }

    // Validate bounded RIFF chunks without decoding or allocating a buffer for the sample data.
    private static void ValidateWave(string path)
    {
        using var stream = File.OpenRead(path);
        using var reader = new BinaryReader(stream);
        if (stream.Length < 12 || !reader.ReadBytes(4).AsSpan().SequenceEqual("RIFF"u8))
            throw new InvalidDataException("Expected a RIFF WAV file.");
        long end = 8L + reader.ReadUInt32();
        if (end < 12 || end > stream.Length || !reader.ReadBytes(4).AsSpan().SequenceEqual("WAVE"u8))
            throw new InvalidDataException("Invalid or truncated WAV header.");

        int alignment = 0;
        uint dataBytes = 0;
        while (stream.Position < end)
        {
            if (end - stream.Position < 8) throw new InvalidDataException("Truncated WAV chunk header.");
            var id = reader.ReadBytes(4).AsSpan();
            uint size = reader.ReadUInt32();
            long next = stream.Position + size + (size & 1);
            if (next > end) throw new InvalidDataException("Truncated WAV chunk.");
            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || alignment != 0) throw new InvalidDataException("Invalid WAV fmt chunk.");
                if (reader.ReadUInt16() != 1) throw new InvalidDataException("Only uncompressed PCM WAV is supported.");
                int channels = reader.ReadUInt16();
                uint rate = reader.ReadUInt32(), byteRate = reader.ReadUInt32();
                alignment = reader.ReadUInt16();
                int bits = reader.ReadUInt16();
                if (channels == 0 || rate == 0 || bits == 0 || bits % 8 != 0 ||
                    alignment != channels * (bits / 8) || byteRate != (long)rate * alignment)
                    throw new InvalidDataException("Invalid PCM frame format.");
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (size == 0 || dataBytes != 0) throw new InvalidDataException("Empty or duplicate WAV data chunk.");
                dataBytes = size;
            }
            stream.Position = next;
        }
        if (alignment == 0 || dataBytes == 0 || dataBytes % alignment != 0)
            throw new InvalidDataException("Expected WAV fmt and nonempty data with complete PCM frames.");
    }
}
