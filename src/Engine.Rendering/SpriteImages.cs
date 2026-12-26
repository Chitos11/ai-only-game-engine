using System.Drawing;

namespace Engine.Rendering;

public readonly record struct ImageRegion(int X, int Y, int Width, int Height);
public sealed record SpriteImage(string Name, string File, string Sha256, PngImage Pixels,
    IReadOnlyDictionary<string, ImageRegion> Regions);

/// <summary>Maps the manifest's full names to texture names and source rectangles once, at load time.</summary>
public sealed class SpriteImages
{
    private readonly Dictionary<string, (string Image, RectangleF Source)> areas = new(StringComparer.Ordinal);
    public IReadOnlyList<SpriteImage> Entries { get; }

    public SpriteImages(IEnumerable<SpriteImage> entries)
    {
        Entries = entries.ToArray();
        foreach (var sheet in Entries)
        {
            areas.Add(sheet.Name, (sheet.Name, new(0, 0, sheet.Pixels.Width, sheet.Pixels.Height)));
            foreach (var (name, region) in sheet.Regions)
                areas.Add(sheet.Name + "/" + name, (sheet.Name, new(region.X, region.Y, region.Width, region.Height)));
        }
    }

    internal (string Image, RectangleF Source) Resolve(string name, RectangleF? source, int index, string? entity)
    {
        if (name == null || !areas.TryGetValue(name, out var area) || source != null && area.Image != name)
            throw new SpriteImageException(index, entity, name, areas.Keys.ToArray(), "unknown image or region");
        if (source is not { } box) return area;
        if (!(box.Left >= 0 && box.Top >= 0 && box.Width >= 0 && box.Height >= 0 &&
              box.Right <= area.Source.Width && box.Bottom <= area.Source.Height))
            throw new SpriteImageException(index, entity, name, areas.Keys.ToArray(), "source outside image");
        return (name, box);
    }
}

public sealed class SpriteImageException : InvalidOperationException
{
    /// <summary>A desktop host can report the actual draw tick after restarting its game.</summary>
    public long? Tick { get; set; }
    public int Index { get; }
    public string? Entity { get; }
    public string? Image { get; }
    public IReadOnlyList<string> Allowed { get; }

    internal SpriteImageException(int index, string? entity, string? image, string[] allowed, string reason)
        : base($"command {index} image '{image}': {reason}") =>
        (Index, Entity, Image, Allowed) = (index, entity, image, allowed);
}
