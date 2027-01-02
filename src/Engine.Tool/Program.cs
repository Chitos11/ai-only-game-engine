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
                    android = "engine android --project DIR [--id ID] [--title NAME]",
                    optionalModules = new { action2d = new[] { "starter", "relay", "sunpost" } },
                    support = IssueReport.Form, issueGuide = IssueReport.Support
                }));
                return 0;
            }
            if (args[0] == "android") return AndroidProject.Create(args);
            if (args[0] != "new") throw new ArgumentException("Expected templates, new or android.");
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

    private static void CopyGuides(string staging, bool models)
    {
        string docs = Directory.CreateDirectory(Path.Combine(staging, "docs")).FullName;
        foreach (string file in Directory.EnumerateFiles(Path.Combine(Root, "docs"), "*.md"))
        {
            if (!models && Path.GetFileName(file) == "models.md") continue;
            string text = File.ReadAllText(file).Replace("](../assets/fonts/", "](../data/fonts/");
            // The repository's keyboard test is outside a generated project.
            text = Regex.Replace(text, @" and \[[^\]]+\]\(\.\./tests/[^)]+\)", "");
            File.WriteAllText(Path.Combine(docs, Path.GetFileName(file)), text.ReplaceLineEndings("\n"));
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
            if (template == "skyway")
            {
                CopyLibrary("Engine.Models");
                CopyLibrary("SharpGLTF.Core");
                CopyLibrary("StbImageSharp");
                File.Copy(Path.Combine(Root, "LICENSE-StbImageSharp.txt"), Path.Combine(staging, "LICENSE-StbImageSharp.txt"));
                File.Copy(Path.Combine(Root, "LICENSE-SharpGLTF.txt"), Path.Combine(staging, "LICENSE-SharpGLTF.txt"));
            }
            CopyLibrary("NVorbis");
            File.Copy(Path.Combine(Root, "LICENSE-NVorbis.txt"), Path.Combine(staging, "LICENSE-NVorbis.txt"));
            string geometry = template == "skyway" ? "ThreeD" : "TwoD";
            foreach (string module in new[] { "Core", "Cli", "Controls", "Rendering", geometry }) CopyLibrary($"Engine.{module}");
            CopyRenderer(staging);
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
                    "NAudio.Core", "NAudio.Midi", "NAudio.WinMM", "NAudio.Vorbis", "System.Numerics.Tensors"];
                foreach (string library in libraries) CopyLibrary(library, windows: true);
                const string notices = "ACTION2D-NOTICES.txt";
                File.Copy(Path.Combine(Root, notices), Path.Combine(staging, notices));
                var action = File.ReadAllText(Path.Combine(Root, "ACTION2D.md"))
                    .Replace("](scenes.md)", "](docs/scenes.md)").Replace("](saves.md)", "](docs/saves.md)");
                File.WriteAllText(Path.Combine(staging, "ACTION2D.md"), action.ReplaceLineEndings("\n"));
            }
            File.Copy(Path.Combine(Root, "LICENSE"), Path.Combine(staging, "ENGINE-LICENSE.txt"));
            File.Copy(Path.Combine(Root, "REPORTING.md"), Path.Combine(staging, "REPORTING.md"));
            CopyGuides(staging, template == "skyway");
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
            File.WriteAllText(Path.Combine(staging, name + ".csproj"), Project(template).ReplaceLineEndings("\n"));
            string guide = Instructions(template) +
                (action2d ? "\nSee ACTION2D.md for physics on both systems and Windows-only audio and D3D11." : "") +
                (template == "skyway" ? "\n" + ShaderInstructions : "") +
                "\nFor an APK run engine android --project .";
            File.WriteAllText(Path.Combine(staging, "AGENTS.md"), guide.ReplaceLineEndings("\n"));
            Directory.Move(staging, destination);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        }
    }

    private static void CopyRenderer(string staging)
    {
        string gpu = Path.Combine(Root, "gpu");
        foreach (string file in new[] { "Engine.Gpu.dll", "SDL3-CS.dll" })
            File.Copy(Path.Combine(gpu, file), Path.Combine(staging, "lib", file));
        foreach (string host in new[] { "linux-x64", "win-x64" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(staging, "lib", "native", host)).FullName;
            foreach (string name in new[] { "SDL3", "SDL3_ttf" })
            {
                string file = host == "linux-x64" ? $"lib{name}.so" : $"{name}.dll";
                File.Copy(Path.Combine(gpu, file), Path.Combine(folder, file));
            }
        }
        foreach (string file in new[] { "LICENSE-SDL.txt", "LICENSE-SDL3-CS.txt", "LICENSE-SDL_ttf.txt" })
            File.Copy(Path.Combine(gpu, file), Path.Combine(staging, file));
        string fonts = Directory.CreateDirectory(Path.Combine(staging, "data", "fonts")).FullName;
        foreach (string file in new[] { "NotoSansKR-Regular.otf", "LICENSE", "NOTICE.txt" })
            File.Copy(Path.Combine(Root, "fonts", file), Path.Combine(fonts, file));
    }

    private const string RendererFiles = """
          <PropertyGroup>
            <GpuHost>$(RuntimeIdentifier)</GpuHost>
            <GpuHost Condition="'$(GpuHost)' == '' and ('$(OS)' == 'Windows_NT' or '$(EngineHeadless)' != 'true')">win-x64</GpuHost>
            <GpuHost Condition="'$(GpuHost)' == ''">linux-x64</GpuHost>
          </PropertyGroup>
          <ItemGroup>
            <None Update="lib/native/$(GpuHost)/*" TargetPath="%(Filename)%(Extension)" CopyToOutputDirectory="PreserveNewest" />
            <None Update="LICENSE-SDL*.txt;LICENSE-NVorbis.txt" CopyToOutputDirectory="PreserveNewest" />
          </ItemGroup>

        """;

    private static string Project(string template) => $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
          <ItemGroup>
            <Reference Include="lib/*.dll" />
            <Reference Include="lib/windows/*.dll" Condition="'$(EngineHeadless)' != 'true'" />
            <None Update="data/**/*;ENGINE-LICENSE.txt;THIRD-PARTY-NOTICES.txt;REPORTING.md;ACTION2D.md;ACTION2D-NOTICES.txt{{(template == "skyway" ? ";LICENSE-SharpGLTF.txt;LICENSE-StbImageSharp.txt" : "")}}" CopyToOutputDirectory="PreserveNewest" />
            <None Update="data/**/*.hlsl" Condition="'$(EngineHeadless)' == 'true'" CopyToOutputDirectory="Never" />
          </ItemGroup>
        {{RendererFiles}}</Project>
        """;

    private const string ShaderInstructions = """

        See docs/models.md for glTF.

        ## Editing shaders on Windows

        SDL uses built-in shaders. Edit data/Surface.hlsl for D3D11. --shader alone selects auto.
        Use the same replay tick for both captures. Check renderer.backend in the JSON response.

            dotnet run -- capture --renderer gpu --ticks 100 --replay data/win.json --out day.png
            dotnet run -- capture --renderer warp --shader data/Prism.hlsl --ticks 100 --replay data/win.json --out prism.png

        Use warp for D3D11 software rendering, or cpu to bypass HLSL. Keep THIRD-PARTY-NOTICES.txt with the game.
        """;

    private static string Instructions(string template) => $$"""
        # Edit and check (.NET 10)
        For a small edit, read only this section. Run overview, edit, then verify.
        On failure read the first mismatch, then the format. Each run builds.

            dotnet run -- overview
            dotnet run -- verify --cases data/cases.json
            dotnet run -- describe --section checks

        ## New features
        Check built-ins first. For PNGs, look for render in overview.

            dotnet run -- api Frame2D
            dotnet run -- verify --cases data/cases.json --render out

        | Built in | Purpose | Query |
        |---|---|---|
        | Collision | Contacts and rays | api CollisionSpace{{(template == "skyway" ? "3" : "2")}}D |
        | Paths | {{(template == "skyway" ? "Pathfinder2D needs Engine.TwoD | api --find Path" : "Grid routes | api Pathfinder2D")}} |
        | Saves | Versioned files | api SaveSlot |
        | Time | Pause and speed | api GameClock |
        | UI | Bind button layout | api UiProfile |
        | Sound | Effects and music | api SoundProfile |

        ```csharp
        static class Guide {
            public static void Draw(Engine.Rendering.Frame2D f, Engine.Controls.ControlState keys) {
                f.Begin(320, 180);
                if (keys.Down("restart")) f.Rectangle(new(0, 0, 8, 8), System.Drawing.Color.Red);
                _ = keys.Pressed("restart");
            }
        }
        ```

        See `describe --section cases` to add {"name":"start","replay":"data/win.json","observe":[0,1]}.
        Reset World in Load. Avoid static state and shared files. Diagnose leaks with --case NAME.
        Repeat --render out for out/1, out/2, etc.
        Set GameCli.Ui for button layout (docs/ui.md).
        {{(template == "skyway" ? "Set GameCli.Collision for contacts (docs/collision-3d.md)." : "Set GameCli.Collision for contacts (docs/collision-2d.md).")}}
        Edit data/input.json and data/fonts.json. Filter frames by --entity ID or --name NAME.

            dotnet run -- describe --command verify
            dotnet run -- input --keys D,Space
            dotnet run -- {{(template == "starter" ? "images" : "sound --replay data/win.json")}}
            dotnet run -- validate --scene data/level.json
            dotnet run -- assets
            dotnet run -- scene
            dotnet run -- run --replay data/win.json
            dotnet run -- inspect --replay data/win.json --ticks 15
            dotnet run -- frame --replay data/win.json --ticks 15 --groups true
            dotnet run -- render --replay data/win.json --ticks 15 --out check.png
            dotnet run -- snapshot --replay data/win.json --ticks 15
            dotnet run -c Release -- perf --replay data/win.json
            dotnet run -- trace --replay data/win.json --out before.jsonl
            dotnet run -- diff --before before.jsonl --replay data/win.json
            dotnet run -- report --out issue.md
            dotnet publish -c Release -o ../game-build

        Keep inputs private. See REPORTING.md. Redact and ask before submitting via {{IssueReport.Form}}
        SDL is the default. Alt+Enter toggles fullscreen.
        `dotnet run -- play --data data --watch true` or `play --scene FILE --watch true`.
        {{(template == "sunpost" ? "Use an existing absolute ENGINE_SAVE_DIR for test saves.\n" : "")}}
        ## Windows

            dotnet run -- capture --replay data/win.json --ticks 15 --out preview.png

        EngineHeadless=false needs Microsoft.WindowsDesktop.App.Ref.
        This template has no random resource. To support --seed, supply GameCli.LoadWithSeed and
        initialize engine.random from the supplied seed. V2 restores it automatically.
        """;
}
