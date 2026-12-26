namespace Engine.Cli;

internal static class AssetPath
{
    public static string Resolve(string directory, string relative, string asset, string format)
    {
        string path = directory;
        foreach (string segment in relative.Replace('\\', '/').Split('/'))
        {
            if (segment == ".") continue;
            if (segment is "" or ".." || segment.Contains(':') || segment.EndsWith(' ') || segment.EndsWith('.'))
                throw new InvalidDataException($"Use a relative path inside the {asset.ToLowerInvariant()} directory.");
            // A successful open on a case-insensitive volume does not verify the spelling on disk.
            if (!Directory.EnumerateFileSystemEntries(path).Select(Path.GetFileName).Contains(segment, StringComparer.Ordinal))
                throw new InvalidDataException($"{format} path not found. Match file and directory names exactly, including case.");
            path = Path.Combine(path, segment);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException($"{asset} paths cannot traverse symbolic links.");
        }
        return path;
    }
}
