using System.Globalization;
using System.Text.Json.Serialization;
using Engine.Core;

namespace Engine.Cli;

internal sealed record AssetRow(string Kind, string Name, string? File, long? Bytes, string? Sha256,
    int UseCount = 0, bool Listed = true,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SceneHash = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null);

internal sealed record AssetPage(bool Ok, int Total, int From, int Limit, int Remaining,
    string? Next, AssetRow[] Assets,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AssetUse[]? Uses,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note);

internal static class AssetQuery
{
    private static readonly string[] Kinds = ["clip", "font", "image", "music", "region", "scene", "sound"];
    private const string Unused = "Not referenced by a scene. Code may still use these assets.";

    private static string[] Available(bool languages, bool particles, bool models)
    {
        string[] kinds = languages ? [.. Kinds, "language"] : Kinds;
        if (models) kinds = [.. kinds, "model"];
        return particles ? [.. kinds, "particle"] : kinds;
    }

    public static object Description(bool languages, bool particles = false, bool models = false) => new
    {
        kinds = Available(languages, particles, models), references = "Mark a string with AssetReference. validate and play check all scenes.",
        lookup = "Use --name NAME to page through uses or --entity ID to find assets referenced by an entity.",
        unused = Unused, pageSize = 100
    };

    public static AssetPage Read<TGame, TInput>(GameCli<TGame, TInput> cli, Dictionary<string, string> options, long seed)
        where TGame : Simulation<TInput> where TInput : struct
    {
        string? kind = options.GetValueOrDefault("--kind"), name = options.GetValueOrDefault("--name");
        string? entity = options.GetValueOrDefault("--entity");
        var kinds = Available(cli.Ui?.Languages != null, cli.Particles != null, cli.Models != null);
        if (kind != null && !kinds.Contains(kind)) throw new ArgumentException($"Expected --kind {string.Join('|', kinds)}.");
        if (!bool.TryParse(options.GetValueOrDefault("--unused", "false"), out bool unused))
            throw new ArgumentException("Expected --unused true or false.");
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");

        var inventory = new AssetInventory(cli.DefaultScene);
        inventory.Read(cli, options.GetValueOrDefault("--scene", GameData.Resolve(cli.DefaultScene)),
            options.GetValueOrDefault("--start-scene"), seed, unused);
        var uses = inventory.Uses.ToLookup(use => (use.Kind, use.Name));
        var rows = inventory.Rows;
        var known = rows.Select(row => (row.Kind, row.Name)).ToHashSet();
        foreach (var group in uses)
            if (!known.Contains(group.Key))
                rows.Add(new(group.Key.Kind, group.Key.Name, null, null, null, Listed: false, Error: "Unresolved reference."));

        bool ok = rows.All(row => row.Error == null);
        var matches = rows.Where(row => (kind == null || row.Kind == kind) && (name == null || row.Name == name))
            .Select(row => row with { UseCount = uses[(row.Kind, row.Name)].Count() })
            .Where(row => (!unused || row.UseCount == 0) &&
                (entity == null || uses[(row.Kind, row.Name)].Any(use => use.Entity == entity)))
            .OrderBy(row => row.Kind, StringComparer.Ordinal).ThenBy(row => row.Name, StringComparer.Ordinal)
            .ThenBy(row => row.File, StringComparer.Ordinal).ToArray();

        // A name can occur in multiple kinds. Keep the matching rows on every page of locations.
        // A model and each of its sidecars share the same scene references.
        AssetUse[]? locations = name == null ? null : matches.Select(row => (row.Kind, row.Name)).Distinct()
            .SelectMany(key => uses[key])
            .Where(use => entity == null || use.Entity == entity).ToArray();
        int total = locations?.Length ?? matches.Length;
        int remaining = Math.Max(0, Math.Max(0, total - from) - limit);
        string? next = null;
        if (remaining > 0)
        {
            var flags = options.Where(p => p.Key is not ("--from" or "--limit" or "--scene"))
                .OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + " " + Quote(p.Value));
            next = string.Join(' ', flags.Append($"--from {from + limit} --limit {limit}"));
        }
        return new(ok, total, from, limit, remaining, next,
            locations == null ? matches.Skip(from).Take(limit).ToArray() : matches,
            locations?.Skip(from).Take(limit).ToArray(), unused ? Unused : null);

        int Number(string key, int fallback)
        {
            if (!options.TryGetValue(key, out string? text)) return fallback;
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value)) return value;
            throw new ArgumentException($"{key} must be a non-negative integer.");
        }

        static string Quote(string key) => key.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/')
            ? key : "'" + key.Replace("'", "'\"'\"'") + "'";
    }
}
