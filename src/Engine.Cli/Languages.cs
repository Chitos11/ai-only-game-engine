using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Engine.Cli;

/// <summary>One file per language alongside the game's UI file, e.g. languages/ko.json.</summary>
public sealed record LanguageFiles(string BaseLanguage, string Directory = "languages")
{
    internal IEnumerable<(string Language, string File)> Entries(string root)
    {
        string folder = Directory.Replace('\\', '/');
        if (folder.Split('/').Any(p => p is "." or "" or ".."))
            throw new InvalidDataException("Expected a relative language folder path inside the data directory.");
        string path = AssetPath.Resolve(root, folder, "Language", "Language");
        foreach (string entry in System.IO.Directory.EnumerateFileSystemEntries(path).Order(StringComparer.Ordinal))
        {
            string file = Path.GetFileName(entry);
            if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                yield return (file[..^5], folder + "/" + file);
        }
    }
}

internal sealed record LanguageIssue(string Language, string File, string Key, string Kind, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? MissingCodePoints = null);

internal sealed class LanguageException(LanguageIssue[] errors) : Exception(errors[0].Message)
{
    public LanguageIssue[] Errors => errors;
}

internal readonly record struct UiFace(string Name, bool Bold);

internal interface IGlyphCoverage
{
    IEnumerable<string> MissingGlyphs(string text, UiFace[] styles, bool requireAll);
}

internal sealed record TranslationReport(bool Ok, string[] Languages, List<LanguageIssue> Errors);

internal sealed class Languages
{
    private sealed class Table(string code, string file)
    {
        public string Code => code;
        public string File => file;
        // Track presence separately so a bad placeholder does not turn into a missing key.
        public readonly HashSet<string> Keys = new(StringComparer.Ordinal);
        public readonly Dictionary<string, TextMessage> Messages = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<string, Table> tables = new(StringComparer.Ordinal);
    private readonly List<LanguageIssue> errors = [];
    private readonly Table basis;
    private Table active;
    public string Current { get; private set; }
    public string[] Codes { get; }
    public int MissingCount => errors.Count(e => e.Kind == "missing");

    private static bool Unreadable(Exception e) => e is InvalidDataException or IOException or
        UnauthorizedAccessException or ArgumentException or NotSupportedException;

    public Languages(LanguageFiles files, string layoutFile, IEnumerable<string> requiredKeys)
    {
        string root = Path.GetDirectoryName(Path.GetFullPath(GameData.Resolve(layoutFile)))!;
        string primary = files.BaseLanguage;
        try
        {
            foreach (var (code, file) in files.Entries(root))
            {
                if (code is "" or "pseudo" or "all" || code.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')) ||
                    !file.EndsWith(".json", StringComparison.Ordinal))
                {
                    errors.Add(new(code, file, "$", "path", "Use a language code such as ko or en-US and the .json extension."));
                    continue;
                }
                var table = new Table(code, file);
                try
                {
                    string path = AssetPath.Resolve(root, file, "Language", "Language");
                    using var json = JsonDocument.Parse(File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)));
                    ReadTable(table, json.RootElement);
                    tables.Add(code, table);
                }
                catch (JsonException e)
                {
                    errors.Add(new(code, file, "$", "json", $"Invalid JSON at line {e.LineNumber + 1}, byte {e.BytePositionInLine}."));
                }
                catch (InvalidOperationException)
                {
                    errors.Add(new(code, file, "$", "json", "Invalid Unicode in language file."));
                }
                catch (Exception e) when (Unreadable(e))
                {
                    errors.Add(new(code, file, "$", "path", PathError(e)));
                }
            }
        }
        catch (Exception e) when (Unreadable(e))
        {
            errors.Add(new(primary, files.Directory, "$", "path", PathError(e)));
        }
        Codes = tables.Keys.ToArray();
        Current = primary;
        if (!tables.TryGetValue(primary, out var original))
        {
            basis = active = new(primary, files.Directory + "/" + primary + ".json");
            errors.Add(new(primary, basis.File, "$", "base", $"Missing or unreadable base language '{primary}'."));
            return;
        }
        active = basis = original;
        foreach (string key in requiredKeys.Distinct())
            if (!basis.Keys.Contains(key))
                errors.Add(new(primary, basis.File, key, "unknownKey", $"Unknown UI translation key '{key}'."));
        foreach (var table in tables.Values)
        {
            if (table == basis) continue;
            foreach (string key in basis.Keys)
                if (!table.Keys.Contains(key))
                    errors.Add(new(table.Code, table.File, key, "missing", $"Missing translation for '{key}'."));
            foreach (string key in table.Keys)
            {
                if (!basis.Keys.Contains(key))
                    errors.Add(new(table.Code, table.File, key, "extra", $"Base language has no key '{key}'."));
                else if (table.Messages.TryGetValue(key, out var message) && basis.Messages.TryGetValue(key, out var source) &&
                    !source.Names.SequenceEqual(message.Names))
                    errors.Add(new(table.Code, table.File, key, "mismatch",
                        $"Placeholder mismatch for '{key}'. Expected [{string.Join(", ", source.Names)}], got [{string.Join(", ", message.Names)}]."));
            }
        }
    }

    private static string PathError(Exception error) => error is InvalidDataException
        ? error.Message : "Cannot read language path inside the game data directory.";

    private void ReadTable(Table table, JsonElement root)
    {
        void Issue(string key, string kind, string message) =>
            errors.Add(new(table.Code, table.File, key, kind, message));
        if (root.ValueKind != JsonValueKind.Object)
        {
            Issue("$", "type", "Expected an object with a strings field.");
            return;
        }
        var numbers = (NumberFormatInfo)NumberFormatInfo.InvariantInfo.Clone();
        var fields = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in root.EnumerateObject())
        {
            if (!fields.Add(field.Name)) Issue(field.Name, "duplicate", "Duplicate language field.");
            if (field.Name is "decimal" or "group")
            {
                if (field.Value.ValueKind != JsonValueKind.String || field.Value.GetString() is not { Length: 1 } separator ||
                    char.IsControl(separator[0]) || char.IsDigit(separator[0]))
                    Issue(field.Name, "separator", "Expected a single separator character.");
                else if (field.Name == "group") numbers.NumberGroupSeparator = separator;
                else numbers.NumberDecimalSeparator = separator;
                continue;
            }
            if (field.Name != "strings") { Issue(field.Name, "unknownField", "Unknown language field."); continue; }
            if (field.Value.ValueKind != JsonValueKind.Object) { Issue("strings", "type", "Expected a key to text map."); continue; }
            foreach (var entry in field.Value.EnumerateObject())
            {
                string key = entry.Name;
                if (!table.Keys.Add(key)) Issue(key, "duplicate", $"Duplicate key '{key}'.");
                if (string.IsNullOrWhiteSpace(key)) Issue(key, "emptyKey", "Expected a nonempty translation key.");
                if (entry.Value.ValueKind != JsonValueKind.String) { Issue(key, "type", "Expected text."); continue; }
                try { table.Messages.TryAdd(key, TextMessage.Parse(key, numbers, entry.Value.GetString()!)); }
                catch (FormatException e) { Issue(key, "placeholder", e.Message); }
            }
        }
        if (!fields.Contains("strings")) Issue("strings", "type", "Missing strings object.");
    }

    public void Validate()
    {
        var failures = errors.Where(e => e.Kind != "missing").ToArray();
        if (failures.Length > 0) throw new LanguageException(failures);
    }

    public TranslationReport Check(Func<ITextMeasurer>? open, IEnumerable<UiElement> definitions)
    {
        var issues = new List<LanguageIssue>(errors);
        try
        {
            using var fonts = open?.Invoke();
            if (fonts is not IGlyphCoverage coverage) throw new InvalidOperationException();
            static UiFace Style(UiElement e) => new(e.Font, e.Bold);
            var labels = definitions.Where(e => e.Kind is "text" or "button" or "input").ToArray();
            var declared = labels.Where(e => e.DeclaredKey != null).GroupBy(e => e.DeclaredKey!)
                .ToDictionary(group => group.Key, group => group.Select(Style).Distinct().ToArray());
            // Code-only keys can be drawn with any UI style. A declared key must work in every use.
            var available = labels.Select(Style).Append(new(UiElement.DefaultFont, false)).Distinct().ToArray();
            foreach (var table in tables.Values)
                foreach (var (key, message) in table.Messages)
                {
                    bool bound = declared.TryGetValue(key, out var styles);
                    string[] missing = message.Samples().SelectMany(sample =>
                        coverage.MissingGlyphs(sample, styles ?? available, bound)).Distinct().ToArray();
                    if (missing.Length > 0)
                        issues.Add(new(table.Code, table.File, key, "missingGlyph",
                            "Missing glyphs for this UI font. Add a fallback in fonts.json.", missing));
                }
        }
        catch (Exception e) when (UiLayout.FontError(e))
        {
            issues.Add(new("*", "fonts.json", "$", "fontsUnavailable", UiLayout.RestoreFonts));
        }
        return new(issues.Count == 0, Codes, issues);
    }

    public void Select(string code)
    {
        if (code == "pseudo") active = basis;
        else if (tables.TryGetValue(code, out var table)) active = table;
        else throw new ArgumentException($"Unknown language '{code}'. Available languages: {string.Join(", ", Codes)}, pseudo.");
        Current = code;
    }

    public TextMessage Find(string key)
    {
        if (!active.Messages.TryGetValue(key, out var message) && !basis.Messages.TryGetValue(key, out message))
            throw new InvalidDataException($"Unknown translation key '{key}' in '{basis.File}'.");
        return Current == "pseudo" ? message.Pseudo : message;
    }
}
