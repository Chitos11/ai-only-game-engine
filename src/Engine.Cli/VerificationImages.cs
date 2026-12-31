using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Engine.Cli;

/// <summary>One numbered directory per invocation, shared by the selected verifications.</summary>
internal sealed class VerificationImages : IDisposable
{
    internal const string Single = "verify";
    readonly string root, folder;
    readonly bool createdRoot;
    bool saved;
    public string? Error { get; private set; }
    public int ExitCode { get; private set; }

    public VerificationImages(string target, IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in names)
        {
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (name.Length == 0 || name[^1] is ' ' or '.' || Encoding.UTF8.GetByteCount(name) > 251 ||
                name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
                stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && stem[..3] is "COM" or "LPT" && "123456789¹²³".Contains(stem[3]))
                throw new ArgumentException($"Invalid case name for --render: '{name}'.");
            if (!seen.Add(name))
                throw new ArgumentException($"Duplicate image name for --render: '{name}'.");
        }
        root = Path.GetFullPath(target);
        createdRoot = !Directory.Exists(root);
        folder = Reserve(root);
    }

    // CreateNew arbitrates between processes. Recheck the directory while owning the
    // reservation since another writer could have finished between the first two checks.
    private static string Reserve(string root)
    {
        Directory.CreateDirectory(root);
        for (long i = 1; ; i++)
        {
            string path = Path.Combine(root, i.ToString(CultureInfo.InvariantCulture));
            if (Path.Exists(path)) continue;
            string marker = path + ".pending";
            if (Path.Exists(marker)) continue;
            FileStream claim;
            try { claim = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None); }
            catch (DirectoryNotFoundException) when (!Directory.Exists(root))
            {
                // An invocation with no images removed its own empty root.
                Directory.CreateDirectory(root);
                continue;
            }
            catch (IOException) when (Path.Exists(marker) || Path.Exists(path)) { continue; }
            try
            {
                if (Path.Exists(path)) continue;
                Directory.CreateDirectory(path);
                return path;
            }
            finally
            {
                claim.Dispose();
                File.Delete(marker);
            }
        }
    }

    public void Capture(string name, Action<string> save)
    {
        if (Error != null) return;
        try
        {
            save(Path.Combine(folder, name + ".png"));
            saved = true;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Error = ex.Message;
            ExitCode = ex is GameFailure ? 3 : 2;
        }
    }

    public void Attach(JsonObject row, string name)
    {
        if (Error == null) row["image"] = Path.Combine(folder, name + ".png");
    }

    public void Dispose()
    {
        // Never recurse or remove files. A concurrent writer can make either directory nonempty.
        static void RemoveEmpty(string path)
        {
            try { Directory.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        if (saved) return;
        RemoveEmpty(folder);
        if (createdRoot) RemoveEmpty(root);
    }
}
