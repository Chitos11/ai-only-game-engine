namespace Engine.Cli;

/// <summary>Resolve the base directory before appending a game's normal save path.</summary>
public static class GameStorage
{
    public static string LocalData()
    {
        if (Environment.GetEnvironmentVariable("ENGINE_SAVE_DIR") is string folder)
        {
            if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
                throw new IOException("ENGINE_SAVE_DIR must be an existing absolute directory.");
            return Path.GetFullPath(folder);
        }

        if (OperatingSystem.IsLinux() &&
            !Path.IsPathFullyQualified(Environment.GetEnvironmentVariable("XDG_DATA_HOME") ?? "") &&
            !Directory.Exists(Environment.GetEnvironmentVariable("HOME")))
            throw new IOException("No home directory.");
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.Create);
        if (!Path.IsPathFullyQualified(root)) throw new IOException("No local data directory.");
        return root;
    }
}
