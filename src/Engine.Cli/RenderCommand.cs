using System.Globalization;
using Engine.Rendering;

namespace Engine.Cli;

/// <summary>Metadata returned by a game's PNG writer. The CLI owns the output stream.</summary>
public sealed record RenderResult(string Driver, string Device)
{
    public int SkippedText { get; init; }
    public int TruncatedLines { get; init; }
    public IReadOnlyList<string> MissingFonts { get; init; } = [];
    public IReadOnlyList<string> MissingCodePoints { get; init; } = [];
    public IReadOnlyList<RenderFallback> Fallbacks { get; init; } = [];
    public IReadOnlyList<string> SyntheticBoldFonts { get; init; } = [];
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

public sealed record RenderFallback(string Requested, string Font, string CodePoint);

/// <summary>Optional portable rendering hook. Discovery does not start a graphics device.</summary>
public sealed class RenderCommand
{
    internal Type? Fonts { get; }
    internal string? Unavailable { get; }
    readonly Func<Frame2D, int, int, Stream, RenderResult>? write;

    public RenderCommand(Type fonts, Func<Frame2D, int, int, Stream, RenderResult> writePng)
    {
        Fonts = fonts;
        write = writePng;
    }

    public RenderCommand(string unavailable) => Unavailable = unavailable;

    internal static (int Width, int Height) Size(string? value, Frame2D frame)
    {
        if (value == null) return (frame.Width, frame.Height);
        if (value.Split('x', 'X') is [var x, var y] &&
            int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out int width) && width > 0 &&
            int.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out int height) && height > 0)
            return (width, height);
        throw new ArgumentException("render --size requires positive dimensions WxH, for example 800x450.");
    }

    internal RenderResult Save(Frame2D frame, int width, int height, string path)
    {
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException("Choose a new --out path. The destination already exists.");
        string directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            RenderResult result;
            using (output) result = write!(frame, width, height, output);
            File.Move(temporary, path, overwrite: false);
            return result;
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }
}
