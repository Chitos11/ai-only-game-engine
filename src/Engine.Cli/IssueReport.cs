using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Engine.Core;

namespace Engine.Cli;

public static class IssueReport
{
    private const string Issues = "https://github.com/Chitos11/ai-only-game-engine/issues";
    public const string Form = Issues + "/new?template=agent-report.yml";
    public static object Support => new
    {
        search = Issues, form = Form,
        draft = "report --out issue.md [--scene FILE] [--replay FILE] [--checks FILE | --ticks N] [--entity ID]",
        publication = "Local draft only. Search for duplicates, redact private data and obtain authorization before posting."
    };

    internal static object Write(Dictionary<string, string> options, Func<string[], object> execute,
        ReplayDiagnostics diagnostics)
    {
        if (!options.Remove("--out", out string? path) ||
            !string.Equals(Path.GetExtension(path), ".md", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("report requires --out NEW-FILE.md.");
        if (options.ContainsKey("--checks") && options.ContainsKey("--ticks"))
            throw new ArgumentException("Choose either --checks or --ticks.");
        var command = options.ContainsKey("--checks") ? "verify" : "run";
        var parameters = options.SelectMany(pair => new[] { pair.Key, pair.Value }).ToArray();
        string expected = "[Describe the expected behavior.]";
        string actual;
        SceneLoadException? scene = null;
        ReplayMismatch? rejected = null;
        try
        {
            var result = execute([command, .. parameters]);
            if (result is Mismatch diff)
            {
                string field = Regex.IsMatch(diff.Path, @"\A(?:tick|state(?:\.[A-Za-z_][A-Za-z_0-9]*|\[[0-9]+\])*)\z")
                    ? diff.Path : "[field]";
                bool privateField = field.Contains("seed", StringComparison.OrdinalIgnoreCase) ||
                    field.Contains("hash", StringComparison.OrdinalIgnoreCase);
                string Value(JsonNode? node) => privateField ? "[redacted]" : Scalar(node);
                expected = $"{field} = {Value(diff.Expected)}";
                actual = $"Exit 1, tick {diff.Tick}, {field} = {(diff.Missing ? "[missing]" : Value(diff.Actual))}.";
            }
            else
            {
                using var json = JsonDocument.Parse(GameJson.Write(result));
                long tick = json.RootElement.GetProperty("tick").GetInt64();
                actual = $"Exit 0, tick {tick}. [Describe the observed problem.]";
            }
        }
        catch (ReplayMismatch mismatch)
        {
            rejected = mismatch;
            actual = $"Exit 2, replay mismatch ({mismatch.Field}).";
        }
        catch (SceneLoadException ex)
        {
            scene = ex;
            // The CLI can return complete diagnostics locally. Keep raw values, IDs, exception
            // text and arbitrary input (including Markdown) out of the shareable draft.
            var locations = ex.Errors.Select(e => Regex.IsMatch(e.Path,
                @"\A\$(?:\.[A-Za-z_][A-Za-z_0-9]*|\[[0-9]+\]|\['[a-z][a-z0-9_]*\.[a-z][a-z0-9_]*'\])*\z")
                ? "- " + e.Path : "- [redacted field]");
            actual = $"Exit 2, {ex.ErrorCount} scene error(s). First {ex.Errors.Count} locations:\n" +
                string.Join('\n', locations);
        }
        catch (GameFailure failure)
        {
            actual = $"Exit 3, tick {failure.Tick}, {failure.Error.GetType().Name}. [Add redacted details if needed.]";
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException
            or JsonException or UnauthorizedAccessException or KeyNotFoundException)
        {
            actual = $"Exit 2, {ex.GetType().Name}. [Add a redacted diagnostic if needed.]";
        }

        if (diagnostics.WarningFields.Any())
            actual += $"\nReplay warnings ({string.Join(", ", diagnostics.WarningFields)}).";

        string example = OperatingSystem.IsWindows() ? $"Game.exe {command}" : $"dotnet run -- {command}";
        if (options.ContainsKey("--scene")) example += " --scene scene.json";
        if (options.ContainsKey("--data")) example += " --data data";
        if (options.ContainsKey("--replay")) example += " --replay replay.json";
        if (options.ContainsKey("--seed")) example += " --seed SEED";
        if (options.ContainsKey("--scene-mismatch")) example += " --scene-mismatch allow";
        if (options.ContainsKey("--entity")) example += " --entity ENTITY_ID";
        if (options.ContainsKey("--checks")) example += " --checks checks.json";
        if (options.TryGetValue("--ticks", out var ticks)) example += " --ticks " +
            (long.TryParse(ticks, out long count) && count >= 0 ? count.ToString() : "COUNT");

        var version = typeof(World).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        string draft = $"""
            <!-- LOCAL DRAFT. Replace placeholders. Remove private details. Search {Issues} and get permission first. -->
            ## Engine and environment
            - Engine {version}
            - {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}
            - SDK [dotnet --version]

            ## Minimal reproduction
            {example}

            [Provide minimal public steps and synthetic input. Replace the example filenames and entity ID.]

            ## Expected behavior
            {expected}

            ## Actual behavior and impact
            {actual}
            """;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(stream);
        writer.WriteLine(draft);
        // Preserve the local draft but return the same exit code and diagnostic as other replay commands.
        if (rejected != null) throw rejected;
        if (scene != null)
            return new { ok = true, published = false, file = Path.GetFullPath(path), support = Support,
                error = scene.Message, scene.Errors, scene.ErrorCount };
        return new { ok = true, published = false, file = Path.GetFullPath(path), support = Support };
    }

    private static string Scalar(JsonNode? value) => value?.GetValueKind() switch
    {
        null or JsonValueKind.Null => "null",
        JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number => value.ToJsonString(),
        _ => "[redacted]"
    };
}
