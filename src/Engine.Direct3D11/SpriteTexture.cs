using System.Numerics;
using Vortice.Direct3D11;

namespace Engine.Direct3D11;

/// <summary>Source rectangle in atlas pixels. Pivot is in the unrotated image's local pixels.</summary>
public readonly record struct SpriteRegion(int X, int Y, int Width, int Height,
    Vector2 Pivot = default, bool PackedClockwise = false);

public enum SpriteBlend { Alpha, Additive }

public sealed class SpriteTexture : IDisposable
{
    internal SpriteRenderer2D? Owner { get; private set; }
    internal ID3D11ShaderResourceView View { get; }
    public int Width { get; }
    public int Height { get; }

    internal SpriteTexture(SpriteRenderer2D owner, ID3D11ShaderResourceView view, int width, int height) =>
        (Owner, View, Width, Height) = (owner, view, width, height);

    public void Dispose()
    {
        if (Owner == null) return;
        Owner.Release(this);
        Owner = null;
        View.Dispose();
    }
}
