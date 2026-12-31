using System.Text.Json.Nodes;

namespace Engine.Cli;

/// <summary>One image destination per selected verification. Never replace an existing file.</summary>
internal sealed class VerificationImages
{
    internal const string Single = "verify";
    readonly Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
    public string? Error { get; private set; }
    public int ExitCode { get; private set; }

    public VerificationImages(string folder, IEnumerable<string> names)
    {
        foreach (string name in names)
        {
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (name.Length == 0 || name[^1] is ' ' or '.' ||
                name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
                stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]))
                throw new ArgumentException($"Invalid case name for --render: '{name}'.");
            var path = Path.GetFullPath(Path.Combine(folder, name + ".png"));
            if (!paths.TryAdd(name, path))
                throw new ArgumentException($"Duplicate image name for --render: '{name}'.");
        }
        // Check every destination before the first Load. Save uses the same atomic create again.
        foreach (string path in paths.Values)
        {
            using var probe = new PendingFile(path, "--render");
        }
    }

    public void Capture(string name, Action<string> save)
    {
        if (Error != null) return;
        try { save(paths[name]); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error = ex.Message;
            ExitCode = ex is GameFailure ? 3 : 2;
        }
    }

    public void Attach(JsonObject row, string name)
    {
        if (Error == null) row["image"] = paths[name];
    }
}
