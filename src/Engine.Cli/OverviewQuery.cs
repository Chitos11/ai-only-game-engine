using System.Text.Json.Nodes;
using Engine.Core;

namespace Engine.Cli;

internal static class OverviewQuery
{
    // Commands are argument arrays, like the retry field. Keep paths with spaces intact.
    public static JsonObject Read<TInput>(string scene, Dictionary<string, string> options,
        Simulation<TInput> game, object state, bool canRender, bool seeded, IReadOnlyList<string>? sounds)
        where TInput : struct
    {
        if (!bool.TryParse(options.GetValueOrDefault("--full", "false"), out bool full))
            throw new ArgumentException("Expected --full true or false.");

        string cwd = Directory.GetCurrentDirectory();
        string Relative(string file) => Path.GetRelativePath(cwd, file).Replace(Path.DirectorySeparatorChar, '/');
        string directory = Path.GetDirectoryName(Path.GetFullPath(scene))!;
        // Generated games load a build copy. Point editors at the project inputs when run there.
        bool project = Directory.EnumerateFiles(cwd, "*.csproj").Any();
        string source = Path.Combine(cwd, "data", Path.GetFileName(scene));
        // Windows may expand a short TEMP path when resolving the scene. Normalize both sides.
        if (project && !options.ContainsKey("--data") && !options.ContainsKey("--scene") &&
            Path.GetRelativePath(Path.Combine(AppContext.BaseDirectory, "data"), directory) == "." && File.Exists(source))
        {
            scene = source;
            directory = Path.GetDirectoryName(source)!;
        }

        string[] sources = project ? ProjectFiles(cwd, ".cs").Select(Relative).Order(StringComparer.Ordinal).ToArray() : [];
        string[] data = Directory.Exists(directory) && (File.Exists(scene) || options.ContainsKey("--data"))
            ? ProjectFiles(directory, ".json").Select(Relative).Order(StringComparer.Ordinal).ToArray() : [];
        string[] selection = options.Where(p => p.Key != "--full").SelectMany(p => new[] { p.Key, p.Value }).ToArray();
        string[] run = ["run", "--ticks", "0", .. selection];
        var result = JsonObject.Create(GameJson.ToElement(new
        {
            ok = true, sources, data, level = Relative(scene), input = GameJson.Schema(typeof(TInput)),
            game.Tick, game.Scene, state, check = run,
            details = new string[][] { ["describe", "--section", "input"], ["describe", "--section", "checks", "--section", "cases"] }
        }))!;
        if (seeded) result["seed"] = long.Parse(options.GetValueOrDefault("--seed", "0"), System.Globalization.CultureInfo.InvariantCulture);
        string suite = Relative(Path.Combine(directory, "cases.json"));
        if (data.Contains(suite))
        {
            result["cases"] = suite;
            try
            {
                var tests = VerificationCase<TInput>.Read(suite, null, seeded, sounds);
                string[] Files(string key) => tests.Where(t => t.Options.ContainsKey(key))
                    .Select(t => t.Options[key]).Distinct(StringComparer.Ordinal).ToArray();
                var replays = Files("--replay");
                var checks = Files("--checks");
                result["replays"] = JsonValue.Create(replays);
                result["checks"] = JsonValue.Create(checks);
                // Recorded starts and case expectations belong to the suite, independently of the selected game.
                if (options.ContainsKey("--scene") || options.ContainsKey("--start-scene") || options.ContainsKey("--seed"))
                    result["note"] = "Cases use their own scenes, starts and seeds. Check the selected game at tick zero.";
                else if (!replays.Concat(checks).Concat(Files("--scene")).All(File.Exists))
                    result["note"] = "Missing case files. Run from the project directory and check the references.";
                else
                {
                    string[] verify = ["verify", "--cases", suite, .. selection];
                    result["check"] = JsonValue.Create(verify);
                    if (canRender) result["render"] = JsonValue.Create<string[]>([.. verify, "--render", "out"]);
                }
            }
            catch (InvalidDataException ex)
            {
                result["caseError"] = ex.Message;
            }
        }
        else
            result["note"] = "No cases.json found. Check the initial state and see the cases schema to add tests.";

        if (!full) Limit(result);
        return result;
    }

    private static IEnumerable<string> ProjectFiles(string root, string extension)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(root));
        while (pending.TryPop(out var current))
        {
            foreach (var entry in current.EnumerateFileSystemInfos())
            {
                if (entry is DirectoryInfo folder)
                {
                    if (folder.Name.StartsWith('.') || folder.Name.Equals("bin", StringComparison.OrdinalIgnoreCase) ||
                        folder.Name.Equals("obj", StringComparison.OrdinalIgnoreCase) ||
                        folder.Name.Equals("lib", StringComparison.OrdinalIgnoreCase) ||
                        (folder.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    pending.Push(folder);
                }
                else if (entry.Extension.Equals(extension, StringComparison.OrdinalIgnoreCase))
                    yield return entry.FullName;
            }
        }
    }

    private static void Limit(JsonObject result)
    {
        // Count the escaped JSON and reserve space for either platform's line ending.
        const int limit = 3000 - 2;
        if (GameJson.Write(result).Length <= limit) return;
        var omitted = new JsonArray();
        result["truncated"] = omitted;
        result["more"] = "Repeat overview with the same options and --full true.";
        var fields = result.Where(p => p.Key is not ("ok" or "more" or "truncated"))
            .OrderByDescending(p => GameJson.Write(p.Value).Length).Select(p => p.Key).ToArray();
        foreach (var field in fields)
        {
            result.Remove(field);
            omitted.Add(field);
            if (GameJson.Write(result).Length <= limit) return;
        }
    }
}
