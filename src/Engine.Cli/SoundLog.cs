using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Core;

namespace Engine.Cli;

/// <summary>Keep cumulative counts for verification, retaining only the requested page for queries.</summary>
internal sealed class SoundLog(IReadOnlyList<string> names, string? name = null, long from = 0, int limit = 0)
{
    private sealed record Request(long Tick, string Name);
    private readonly Dictionary<string, long> _counts = names.ToDictionary(n => n, _ => 0L);
    private readonly Dictionary<string, long> _last = [];
    private readonly List<Request> _sounds = [];
    private readonly List<object> _changes = [];
    private long _musicCount;
    public string? Music { get; private set; }

    public void Select(long tick, string? name, SoundAssets assets)
    {
        if (Music == name) return;
        if (name != null && !assets.Music.ContainsKey(name))
            throw new InvalidDataException($"Unknown music '{name}' at tick {tick}.");
        Music = name;
        _musicCount++;
        if (limit > 0 && _changes.Count < 100) _changes.Add(new { tick, name });
    }

    private long _total;
    private long _matched;

    public static SoundLog Query(IReadOnlyList<string> names, Dictionary<string, string> options)
    {
        string? name = options.GetValueOrDefault("--name");
        if (name != null && !names.Contains(name)) throw new ArgumentException($"Unknown sound '{name}'.");
        if (!long.TryParse(options.GetValueOrDefault("--from", "0"), NumberStyles.None, CultureInfo.InvariantCulture, out long from))
            throw new ArgumentException("--from must be a non-negative integer.");
        if (!int.TryParse(options.GetValueOrDefault("--limit", "100"), NumberStyles.None, CultureInfo.InvariantCulture, out int limit) || limit == 0)
            throw new ArgumentException("--limit must be a positive integer.");
        return new(names, name, from, limit);
    }

    public void Record(long tick, IReadOnlyList<string> requests)
    {
        foreach (var sound in requests)
        {
            _counts[sound]++;
            _last[sound] = tick;
            _total++;
            if (name != null && sound != name) continue;
            if (_matched++ >= from && _sounds.Count < limit) _sounds.Add(new(tick, sound));
        }
    }

    public long Count(string sound) => _counts[sound];

    public long? LastTick(string sound) => _last.TryGetValue(sound, out var tick) ? tick : null;

    public object Result(long tick, bool includeMusic, object? mix)
    {
        long remaining = Math.Max(0, _matched - from - _sounds.Count);
        var result = new
        {
            ok = true, tick, total = _total, counts = _counts, matched = _matched, from, limit, remaining,
            next = remaining > 0 ? $"--from {from + _sounds.Count} --limit {limit}" : null,
            sounds = _sounds
        };
        if (!includeMusic && mix == null) return result;
        var body = JsonObject.Create(GameJson.ToElement(result))!;
        if (includeMusic)
        {
            body["music"] = JsonNode.Parse(GameJson.Write(_changes));
            body["musicCount"] = _musicCount;
        }
        if (mix != null) body["mix"] = JsonNode.Parse(GameJson.Write(mix));
        return body;
    }
}
