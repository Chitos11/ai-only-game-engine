using System.Text.RegularExpressions;
using Engine.Cli;
using Engine.Core;

namespace Engine.Tool;

internal static class Program
{
    private static readonly string Root = AppContext.BaseDirectory;
    private static readonly string[] Templates = ["starter", "relay", "sunpost", "skyway"];

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "--help" or "help" or "templates")
            {
                Console.WriteLine(GameJson.Write(new
                {
                    ok = true, templates = Templates,
                    usage = "engine new --name Sample --template starter --out ./Sample",
                    optionalModules = new { action2d = new[] { "starter", "relay", "sunpost" } },
                    support = IssueReport.Form, issueGuide = IssueReport.Support
                }));
                return 0;
            }
            if (args[0] != "new") throw new ArgumentException("Expected templates or new.");
            var options = new Dictionary<string, string>();
            for (int i = 1; i < args.Length; i += 2)
            {
                if (args[i] is not ("--name" or "--template" or "--out" or "--modules") ||
                    i + 1 == args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal) ||
                    !options.TryAdd(args[i], args[i + 1]))
                    throw new ArgumentException($"Unexpected, incomplete or repeated option '{args[i]}'.");
            }
            string name = options.GetValueOrDefault("--name", "MyGame");
            string template = options.GetValueOrDefault("--template", "starter");
            if (!Regex.IsMatch(name, @"\A[A-Za-z][A-Za-z0-9_-]{0,63}\z") ||
                Regex.IsMatch(name, @"\A(CON|PRN|AUX|NUL|COM\d|LPT\d)\z", RegexOptions.IgnoreCase))
                throw new ArgumentException("Use a project name starting with a letter, then letters, digits, _ or -.");
            if (!Templates.Contains(template)) throw new ArgumentException($"Unknown template '{template}'.");
            string? modules = options.GetValueOrDefault("--modules");
            if (modules != null && (modules != "action2d" || template == "skyway"))
                throw new ArgumentException("Use --modules action2d with starter, relay or sunpost.");
            string destination = Path.GetFullPath(options.GetValueOrDefault("--out", name));
            Generate(name, template, destination, modules == "action2d");
            Console.WriteLine(GameJson.Write(new
            {
                ok = true, template, project = Path.Combine(destination, name + ".csproj"),
                scene = Path.Combine(destination, "data", "level.json"),
                support = IssueReport.Support
            }));
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(GameJson.Write(new { ok = false, error = ex.Message, issueGuide = IssueReport.Support }));
            return 2;
        }
    }

    private static void Generate(string name, string template, string destination, bool action2d)
    {
        destination = Path.TrimEndingDirectorySeparator(destination);
        if (Directory.Exists(destination) || File.Exists(destination))
            throw new IOException("Choose a new output directory. Existing files were left unchanged.");

        string source = Path.Combine(Root, "templates", template);
        string staging = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        Directory.CreateDirectory(staging);
        try
        {
            Directory.CreateDirectory(Path.Combine(staging, "lib", "windows"));
            void CopyLibrary(string library, bool windows = false)
            {
                string file = Path.Combine(windows ? "windows" : "", library + ".dll");
                File.Copy(Path.Combine(Root, file), Path.Combine(staging, "lib", file));
            }
            string geometry = template == "skyway" ? "ThreeD" : "TwoD";
            foreach (string module in new[] { "Core", "Cli", geometry }) CopyLibrary($"Engine.{module}");
            CopyLibrary("Engine.Windows", windows: true);
            if (template == "skyway" || action2d)
            {
                string[] libraries = ["Engine.Direct3D11", "Vortice.Direct3D11", "Vortice.D3DCompiler",
                    "Vortice.DirectX", "Vortice.DXGI", "Vortice.Mathematics", "SharpGen.Runtime", "SharpGen.Runtime.COM"];
                foreach (string library in libraries) CopyLibrary(library, windows: true);
                const string notices = "THIRD-PARTY-NOTICES.txt";
                File.Copy(Path.Combine(Root, notices), Path.Combine(staging, notices));
            }
            if (action2d)
            {
                CopyLibrary("Engine.Physics2D");
                CopyLibrary("Aether.Physics2D");
                CopyLibrary("Engine.ThreeD");
                string[] libraries = ["Engine.Audio",
                    "NAudio.Core", "NAudio.Midi", "NAudio.WinMM", "NAudio.Vorbis", "NVorbis", "System.Numerics.Tensors"];
                foreach (string library in libraries) CopyLibrary(library, windows: true);
                foreach (var file in new[] { "ACTION2D.md", "ACTION2D-NOTICES.txt" })
                    File.Copy(Path.Combine(Root, file), Path.Combine(staging, file));
            }
            File.Copy(Path.Combine(Root, "LICENSE"), Path.Combine(staging, "ENGINE-LICENSE.txt"));
            File.Copy(Path.Combine(Root, "REPORTING.md"), Path.Combine(staging, "REPORTING.md"));
            foreach (string path in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string target = Path.Combine(staging, Path.GetRelativePath(source, path));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(path, target);
            }
            if (template is "sunpost" or "skyway")
                File.Copy(Path.Combine(Root, "templates", "relay", "data", "pickup.wav"),
                    Path.Combine(staging, "data", "pickup.wav"));
            File.Copy(Path.Combine(Root, "Game.props"), Path.Combine(staging, "Directory.Build.props"));
            File.WriteAllText(Path.Combine(staging, name + ".csproj"), Project.ReplaceLineEndings("\n"));
            string verify = template == "relay" ? "--replay data/hit.json --entity player" : "--replay data/win.json";
            string guide = Instructions(verify) +
                (action2d ? "\nSee ACTION2D.md for physics on both systems and Windows-only audio and D3D11." : "") +
                (template == "skyway" ? "\n" + ShaderInstructions : "");
            File.WriteAllText(Path.Combine(staging, "AGENTS.md"), guide.ReplaceLineEndings("\n"));
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
          <ItemGroup>
            <Reference Include="lib/*.dll" />
            <Reference Include="lib/windows/*.dll" Condition="'$(EngineHeadless)' != 'true'" />
            <None Update="data/**/*;ENGINE-LICENSE.txt;THIRD-PARTY-NOTICES.txt;REPORTING.md;ACTION2D.md;ACTION2D-NOTICES.txt" CopyToOutputDirectory="PreserveNewest" />
            <None Update="data/**/*.wav;data/**/*.hlsl" Condition="'$(EngineHeadless)' == 'true'" CopyToOutputDirectory="Never" />
          </ItemGroup>
        </Project>
        """;

    private const string ShaderInstructions = """

        ## Editing shaders on Windows

        Edit data/Surface.hlsl or supply another trusted file with VSMain and PSMain.
        Use the same replay tick for both captures. Check renderer.backend in the JSON response.

            dotnet run -- capture --renderer gpu --ticks 100 --replay data/win.json --out day.png
            dotnet run -- capture --renderer warp --shader data/Prism.hlsl --ticks 100 --replay data/win.json --out prism.png

        Use warp for D3D11 software rendering, or cpu to bypass HLSL. Keep THIRD-PARTY-NOTICES.txt with the game.
        """;

    private static string Instructions(string replay) => $"""
        # Developing this game

        Use the .NET 10 SDK on Windows or Linux. Both support describe, validate, run, verify,
        inspect, snapshot, trace, diff and report. Run these commands from this directory.

            dotnet run -- describe
            dotnet run -- validate --scene data/level.json
            dotnet run -- inspect --replay data/win.json --ticks 15
            dotnet run -- snapshot --replay data/win.json --ticks 15
            dotnet run -- run --replay data/win.json
            dotnet run -- verify {replay} --checks data/checks.json
            dotnet publish -c Release -o ../game-build

        Only the Windows desktop build supports capture, play and recording.

            dotnet run -- capture --replay data/win.json --ticks 15 --out preview.png
            dotnet run -- play --record round.json
            dotnet run -- run --replay round.json

        Running without arguments starts play on Windows and shows help in headless builds. Override the
        default with dotnet run -p:EngineHeadless=true -- --help or compile for Windows with
        dotnet build -p:EngineHeadless=false. Keep Directory.Build.props and lib/windows
        when moving between systems. Put Windows-specific code in *.Windows.cs files.

        Edit the C# source and data/level.json. Use the scene schema in describe for registered names.
        List entities in spawn order and supply every coordinate of each vector.
        Keep the lib directory for builds and ship ENGINE-LICENSE.txt.
        Use verify after changes. Preserve the first differing tick and entity ID if a check fails.

        ## Comparing changes

        Before editing code or a scene, save a baseline to a new file.

            dotnet run -- trace --replay data/win.json --out before.jsonl

        After editing, rerun the same inputs and check the first changed tick and field.

            dotnet run -- diff --before before.jsonl --replay data/win.json

        Exit 0 means the sampled values, hashes, inputs and endings match. On exit 1, read
        tick, differences and input. Use --after other.jsonl instead of --replay to compare files.
        Keep traces local. They can contain private scene data, inputs and seeds.

        ## Recording and replay

        Pick a new recording filename each time. The bundled v1 files are input arrays.
        Play saves v2 with the initial scene hash, tick rate, versions and the last round's inputs.
        Restart from the same scene and seed and clear the previous inputs. Keep the starting scene.
        Use validate --scene data/level.json for sceneHash and describe for both replay formats.
        A different scene fails with exit 2. Use --scene-mismatch allow only for a deliberate edit.
        Read warnings for allowed edits and version differences. Tick rates and seeds must match.
        This template has no random resource. To support --seed, supply GameCli.LoadWithSeed and
        initialize engine.random from the supplied seed. V2 restores it automatically.

        ## Engine issues

        If the engine blocks development, read [REPORTING.md](REPORTING.md).
        Run `dotnet run -- report --out issue.md` to prepare a local draft.
        Review the contents, remove private details and check for duplicates.
        With permission, submit through {IssueReport.Form}
        Otherwise keep the draft local and give its path to the operator.
        """;
}
