using Engine.Cli;
using Engine.Core;
using Engine.Rendering;
using SDL3;
using System.Text.Json;

namespace Engine.Gpu;

/// <summary>Creates a CLI hook without loading SDL or opening any game files.</summary>
public static class Offscreen
{
    public static RenderCommand Command(Action<FrameDevice>? registerImages = null) =>
        Command<object>((device, _) => registerImages?.Invoke(device));

    public static RenderCommand Command<TGame>(Action<FrameDevice, TGame> register) =>
        new(typeof(FontManifest), (game, frame, width, height, output) =>
        {
            try
            {
                return Render(frame, width, height, output, device => register(device, (TGame)game));
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
                or TypeInitializationException or FileNotFoundException)
            {
                throw new InvalidDataException("Cannot load the x64 SDL3 and SDL3_ttf libraries. " +
                    "Restore the game runtime files." + DriverHelp, e);
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException(e.Message + (e.Message.Contains("initialize SDL") ? DriverHelp : ""), e);
            }
        }) { OpenFonts = () => OpenFonts(AppContext.BaseDirectory) };

    internal static FrameDevice.FontBook OpenFonts(string root)
    {
        var book = new FrameDevice.FontBook(null);
        try
        {
            RegisterFonts(book, root);
            if (!book.HasFonts) throw new InvalidDataException("No fonts registered in data/fonts.json.");
            return book;
        }
        catch { book.Dispose(); throw; }
    }

    static string DriverHelp => OperatingSystem.IsLinux()
        ? " For software Vulkan (lavapipe) on Debian/Ubuntu, install mesa-vulkan-drivers and libvulkan1 with apt."
        : "";

    static RenderResult Render(Frame2D frame, int width, int height, Stream output, Action<FrameDevice>? registerImages)
    {
        FrameDevice.CheckSize(width, height);
        bool headless = OperatingSystem.IsLinux() && SDL.GetHint("SDL_VIDEO_DRIVER") == null;
        if (headless) SDL.SetHint("SDL_VIDEO_DRIVER", "offscreen");
        try
        {
            using var device = new FrameDevice();
            device.RegisterImages(frame.Images);
            registerImages?.Invoke(device);
            RegisterFonts(device, AppContext.BaseDirectory);
            var pixels = device.Render(frame, width, height);
            var warnings = new List<string>();
            if (pixels.SkippedText > 0)
                warnings.Add("Register a family or fallback in data/fonts.json to show text skipped for lack of a matching font.");
            else if (pixels.MissingFonts.Count > 0)
                warnings.Add("Map unknown font names in data/fonts.json to avoid substituting a fallback.");
            if (pixels.MissingCodePoints.Count > 0 && pixels.SkippedText == 0)
                warnings.Add("Add a fallback covering the missing characters in data/fonts.json to display the listed code points.");
            if (pixels.TruncatedLines > 0)
                warnings.Add("Widen the text box or reduce the font size to display text shortened to fit.");
            Png.Write(output, width, height, pixels.Rgba);
            static string Code(int value) => $"U+{value:X4}";
            return new(device.Backend, device.DeviceName)
            {
                SkippedText = pixels.SkippedText, TruncatedLines = pixels.TruncatedLines,
                MissingFonts = pixels.MissingFonts, MissingCodePoints = pixels.MissingCodePoints.Select(Code).ToArray(),
                Fallbacks = pixels.Fallbacks.Select(f => new RenderFallback(f.Requested, f.Font, Code(f.CodePoint))).ToArray(),
                SyntheticBoldFonts = pixels.SyntheticBoldFonts, Warnings = warnings
            };
        }
        finally { if (headless) SDL.ResetHint("SDL_VIDEO_DRIVER"); }
    }

    // Resolve each component under the deployed game root, even when the current directory is elsewhere.
    static string LocalFile(string root, string file)
    {
        string[] parts = file.Replace('\\', '/').Split('/');
        if (Path.IsPathRooted(file) || file.Contains(':') || parts.Any(p => p is "" or "." or ".."))
            throw new InvalidDataException("Use a project-relative file inside the game directory.");
        string path = root;
        foreach (string part in parts)
        {
            path = Path.Combine(path, part);
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Use a file inside the game directory without symbolic links.");
        }
        return path;
    }

    internal static void RegisterFonts(FrameDevice device, string root)
    {
        try { RegisterFonts(device.Fonts, root); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException
            or TypeInitializationException or FileNotFoundException)
        {
            throw new InvalidDataException("Restore the x64 SDL3 and SDL3_ttf libraries and data/fonts.json.", e);
        }
    }

    static void RegisterFonts(FrameDevice.FontBook book, string root)
    {
        const string path = "data/fonts.json";
        if (!File.Exists(Path.Combine(root, path))) return;
        FontManifest manifest;
        try { manifest = GameJson.Read<FontManifest>(LocalFile(root, path)); }
        catch (JsonException e) { throw new InvalidDataException($"{path} line {e.LineNumber + 1}, {e.Path}: {e.Message}", e); }
        catch (InvalidDataException e) { throw new InvalidDataException($"{path}: {e.Message}", e); }
        var fallbacks = new SortedDictionary<int, string>();
        var files = new Dictionary<string, FrameDevice.FontData>(StringComparer.Ordinal);
        for (int i = 0; i < manifest.Fonts.Length; i++)
        {
            try
            {
                var item = manifest.Fonts[i] ?? throw new InvalidDataException("Expected a font entry.");
                string file = LocalFile(root, item.File);
                if (!files.TryGetValue(file, out var data)) files.Add(file, data = new(file));
                book.Register(item.Name, data, item.Bold);
                if (item.Fallback is int order && (order < 1 || fallbacks.ContainsValue(item.Name) ||
                    !fallbacks.TryAdd(order, item.Name)))
                    throw new InvalidDataException("Use unique positive fallback positions and list each family once.");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            {
                throw new InvalidDataException($"{path} fonts[{i}]: {e.Message} Check the manifest and restore the font files.", e);
            }
        }
        foreach (string family in fallbacks.Values) book.AddFallback(family);
    }
}
