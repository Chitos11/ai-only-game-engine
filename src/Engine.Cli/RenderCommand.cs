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
    internal Func<ITextMeasurer>? OpenFonts { get; init; }
    internal Type? Fonts { get; }
    internal string? Unavailable { get; }
    readonly Func<object, Frame2D, int, int, Stream, RenderResult>? write;

    public RenderCommand(Type fonts, Func<Frame2D, int, int, Stream, RenderResult> writePng)
    {
        Fonts = fonts;
        write = (_, frame, width, height, stream) => writePng(frame, width, height, stream);
    }

    public RenderCommand(Type fonts, Func<object, Frame2D, int, int, Stream, RenderResult> writePng)
    {
        Fonts = fonts;
        write = writePng;
    }

    public RenderCommand(string unavailable) => Unavailable = unavailable;

    internal static System.Drawing.Size Size(string? value, System.Drawing.Size fallback, string command)
    {
        if (value == null) return fallback;
        if (value.Split('x', 'X') is [var x, var y] &&
            int.TryParse(x, NumberStyles.None, CultureInfo.InvariantCulture, out int width) && width > 0 &&
            int.TryParse(y, NumberStyles.None, CultureInfo.InvariantCulture, out int height) && height > 0)
            return new(width, height);
        throw new ArgumentException($"{command} --size requires positive dimensions WxH, for example 800x450.");
    }

    internal RenderResult Save(object game, Frame2D frame, int width, int height, string path)
    {
        using var output = new PendingFile(path, "--out");
        var result = write!(game, frame, width, height, output.Stream);
        output.Publish();
        return result;
    }
}

/// <summary>Test write access before starting work. Only expose a complete file, without replacing a racing writer.</summary>
internal sealed class PendingFile : IDisposable
{
    readonly string temporary;
    bool published;
    internal string Path { get; }
    internal FileStream Stream { get; }

    internal PendingFile(string target, string option)
    {
        Path = System.IO.Path.GetFullPath(target);
        if (File.Exists(Path) || Directory.Exists(Path))
            throw new IOException($"Choose a new {option} path. The destination already exists.");
        string directory = System.IO.Path.GetDirectoryName(Path)!;
        Directory.CreateDirectory(directory);
        temporary = System.IO.Path.Combine(directory, System.IO.Path.GetRandomFileName());
        Stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    internal void Publish()
    {
        Stream.Dispose();
        File.Move(temporary, Path, overwrite: false);
        published = true;
    }

    public void Dispose()
    {
        Stream.Dispose();
        if (!published) File.Delete(temporary);
    }
}
