using System.Security;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Engine.Tool;

internal static class AndroidProject
{
    // Names also appear in Java (the activity name), not just in the manifest.
    const string Reserved = " abstract assert boolean break byte case catch char class const continue default do " +
        "double else enum extends false final finally float for goto if implements import instanceof int interface " +
        "long native new null package private protected public return short static strictfp super switch synchronized " +
        "this throw throws transient true try void volatile while ";

    public static int Create(string[] args)
    {
        var options = new Dictionary<string, string>();
        for (int i = 1; i < args.Length; i += 2)
        {
            if (args[i] is not ("--project" or "--id" or "--title") || i + 1 >= args.Length ||
                string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                !options.TryAdd(args[i], args[i + 1]))
                throw new ArgumentException($"Unexpected, incomplete or repeated option '{args[i]}'.");
        }
        if (!options.TryGetValue("--project", out string? directory))
            throw new ArgumentException("Use engine android --project DIR [--id ID] [--title NAME].");
        string root = Path.GetFullPath(directory);
        string output = Path.Combine(root, "android");
        if (Path.Exists(output) || new DirectoryInfo(output).LinkTarget != null)
            throw new ArgumentException("android already exists. Nothing was changed.");
        string[] projects = Directory.Exists(root) ? Directory.GetFiles(root, "*.csproj") : [];
        if (projects.Length != 1 || !Directory.Exists(Path.Combine(root, "data")) ||
            !new[] { "Directory.Build.props", "Program.cs", "lib/Engine.Core.dll", "lib/Engine.Cli.dll" }
                .All(path => File.Exists(Path.Combine(root, path))) ||
            !Regex.IsMatch(Path.GetFileNameWithoutExtension(projects[0]), @"\A[A-Za-z][A-Za-z0-9_-]{0,63}\z"))
            throw new ArgumentException("Expected a game project made by engine new.");

        string name = Path.GetFileNameWithoutExtension(projects[0]);
        string gpu = Path.Combine(root, "lib", "Engine.Gpu.dll");
        string expected = Path.Combine(AppContext.BaseDirectory, "gpu", "Engine.Gpu.dll");
        if (!File.Exists(gpu) || !File.ReadAllBytes(expected).AsSpan().SequenceEqual(File.ReadAllBytes(gpu)))
            throw new ArgumentException("Missing or mismatched lib/Engine.Gpu.dll. Use the SDK that generated this game.");
        string id = options.GetValueOrDefault("--id", "dev.game." + name.ToLowerInvariant().Replace("-", ""));
        if (id.Length > 223 || !Regex.IsMatch(id, @"\A[A-Za-z][A-Za-z0-9_]*(\.[A-Za-z][A-Za-z0-9_]*)+\z") ||
            id.Split('.').Any(part => Reserved.Contains($" {part} ", StringComparison.Ordinal)))
            throw new ArgumentException("Invalid Android application ID. Use at least two dot-separated Java names.");
        string title = options.GetValueOrDefault("--title", name);
        if (title.Any(char.IsControl) || title.Contains("$(") || title.Contains("@(") || title.Contains("%("))
            throw new ArgumentException("Use a single line of plain text for the Android title.");

        string[] files = ["Android.csproj", "Directory.Build.props", "Properties/AndroidManifest.xml",
            ".host/Game.csproj", ".host/GameActivity.cs", "README.md"];
        string staging = Path.Combine(root, $".android-{Guid.NewGuid():N}");
        try
        {
            foreach (string file in files)
            {
                using var stream = typeof(AndroidProject).Assembly.GetManifestResourceStream("Android." + Path.GetFileName(file))
                    ?? throw new IOException($"Missing SDK resource for {file}.");
                using var reader = new StreamReader(stream);
                string text = reader.ReadToEnd().ReplaceLineEndings("\n")
                    .Replace("__ID__", id).Replace("__NAME__", name).Replace("__TITLE__", SecurityElement.Escape(title));
                string path = Path.Combine(staging, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
            }
            Directory.Move(staging, output);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }

        Console.WriteLine(JsonSerializer.Serialize(new
        {
            ok = true, id, title, files = files.Select(f => "android/" + f),
            build = "dotnet build android", apk = $"android/out/{name}-arm64.apk",
            warning = "Choose your own permanent application ID before release. This APK uses the SDK debug key."
        }));
        return 0;
    }
}
