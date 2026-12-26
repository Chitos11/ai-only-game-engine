using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Core;

namespace Engine.Cli;

internal static class SceneQuery
{
    public static SceneList? List(string path)
    {
        string full = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(full)!;
        return SceneList.Parse(File.ReadAllText(full), relative =>
        {
            // The manifest itself and every nested segment follow the same link and spelling policy.
            AssetPath.Resolve(directory, Path.GetFileName(full), "Scene", "JSON");
            return File.ReadAllText(AssetPath.Resolve(directory, relative, "Scene", "JSON"));
        });
    }

    public static JsonObject WithScene<T>(Simulation<T> game, string command, object result)
    {
        var body = JsonObject.Create(GameJson.ToElement(result))!;
        body["scene"] = game.Scene;
        body["sceneStartTick"] = game.SceneStartTick;
        if (command is "scene" or "validate")
        {
            body["startScene"] = game.StartScene;
            body["defaultStart"] = game.Scenes!.Start;
            body["scenes"] = JsonNode.Parse(GameJson.Write(game.SceneSummaries));
            body["unreachable"] = JsonNode.Parse(GameJson.Write(game.UnreachableScenes));
        }
        return body;
    }

    public static object Read<T>(Simulation<T> game, Dictionary<string, string> options)
    {
        string? name = options.GetValueOrDefault("--prefab"), id = options.GetValueOrDefault("--entity");
        if (name != null && id != null) throw new ArgumentException("Use either --prefab or --entity.");
        if (name == null && (options.ContainsKey("--from") || options.ContainsKey("--limit")))
            throw new ArgumentException("--from and --limit require --prefab.");
        var scene = game.InspectScene(id);
        if (scene.Entity is { } entity)
            return new { ok = true, entity = entity.Id, entity.Components, scene.Sources };
        if (name == null)
            return new
            {
                ok = true, scene.EntityCount,
                prefabs = scene.Prefabs.ToDictionary(p => p.Key, p => new { p.Value.Prefab, uses = p.Value.Entities.Count })
            };

        if (!scene.Prefabs.TryGetValue(name, out var prefab)) throw new KeyNotFoundException($"Unknown prefab '{name}'.");
        int from = Number("--from", 0), limit = Number("--limit", 100);
        if (limit == 0) throw new ArgumentException("--limit must be positive.");
        var entities = prefab.Entities.Skip(from).Take(limit).ToArray();
        int total = prefab.Entities.Count, remaining = Math.Max(0, total - from - entities.Length);
        return new
        {
            ok = true, name, prefab.Prefab, prefab.Components, total, from, limit, remaining,
            next = remaining > 0 ? $"--from {from + entities.Length} --limit {limit}" : null, entities
        };

        int Number(string key, int fallback)
        {
            if (!options.TryGetValue(key, out string? value)) return fallback;
            if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int result)) return result;
            throw new ArgumentException($"{key} must be a non-negative integer.");
        }
    }
}
