using System.Numerics;
using Engine.Direct3D11;

namespace Engine.Windows.Tests;

public class SpriteRendererTests
{
    private static Matrix3x2 At(float x, float y) => Matrix3x2.CreateTranslation(x, y);

    [Fact]
    public void WarpBatchesAtlasSpritesRespectsPivotsRotatedPackingAndView()
    {
        using var gpu = new SpriteRenderer2D(31, 19, ShaderDriver.Warp);
        using var atlas = gpu.CreateTexture(3, 2, [Color.Red.ToArgb(), Color.Green.ToArgb(), Color.Blue.ToArgb(),
            Color.Yellow.ToArgb(), Color.Magenta.ToArgb(), Color.Cyan.ToArgb()]);
        gpu.Begin(0xff223344, At(2, 1));
        gpu.Draw(atlas, At(0, 0));
        gpu.Draw(atlas, At(8, 4), new SpriteRegion(1, 0, 1, 2, new(1, 0), true));
        gpu.Draw(atlas, At(-50, 0));
        gpu.End();
        Assert.Equal(2, gpu.VisibleSprites);
        Assert.Equal(1, gpu.DrawCalls);
        Assert.Equal(Color.Red.ToArgb(), gpu.Pixels[31 + 2]);
        Assert.Equal(Color.Cyan.ToArgb(), gpu.Pixels[62 + 4]);
        Assert.Equal(Color.Green.ToArgb(), gpu.Pixels[5 * 31 + 9]);
        Assert.Equal(Color.Magenta.ToArgb(), gpu.Pixels[5 * 31 + 10]);
        Assert.Equal(unchecked((int)0xff223344), gpu.Pixels[^1]);
    }

    [Fact]
    public void StableLayersAlphaTintAndAdditiveBlendAreVisibleInTheReadback()
    {
        using var gpu = new SpriteRenderer2D(5, 5, ShaderDriver.Warp);
        using var white = gpu.CreateTexture(1, 1, [-1]);
        using var blue = gpu.CreateTexture(1, 1, [Color.Blue.ToArgb()]);
        gpu.Begin(0xff000000);
        gpu.Draw(white, At(1, 1), layer: 1, tint: 0x80ff0000);
        gpu.Draw(blue, At(1, 1));
        gpu.Draw(white, At(1, 1), layer: 1, tint: 0x8000ff00, blend: SpriteBlend.Additive);
        gpu.Draw(white, At(2, 1), tint: 0xff112233);
        gpu.Draw(white, At(2, 1), tint: 0xff332211);
        gpu.End();
        // Blue, then three adjacent white alpha sprites across two layers, then additive.
        Assert.Equal(3, gpu.DrawCalls);
        var mixed = Color.FromArgb(gpu.Pixels[6]);
        Assert.InRange((int)mixed.R, 127, 128);
        Assert.InRange((int)mixed.G, 127, 128);
        Assert.InRange((int)mixed.B, 127, 128);
        Assert.Equal(255, mixed.A);
        Assert.Equal(0x332211, gpu.Pixels[7] & 0xffffff);
    }

    [Fact]
    public void DynamicBufferRolloverInvalidUsageAndShaderRecovery()
    {
        using var gpu = new SpriteRenderer2D(65, 33, ShaderDriver.Warp);
        using var tex = gpu.CreateTexture(1, 1, [-1]);
        Assert.Throws<InvalidOperationException>(() => gpu.Draw(tex, At(1, 1)));
        Assert.Throws<InvalidDataException>(() => gpu.SetShader("broken"));
        gpu.Begin();
        Assert.Throws<ArgumentException>(() => gpu.Draw(tex, At(0, 0), new SpriteRegion(0, 0, 2, 1)));
        for (int y = 0; y < 33; y++)
            for (int x = 0; x < 65; x++) gpu.Draw(tex, At(x, y));
        gpu.End();
        Assert.True(gpu.DrawCalls is > 1 and < 5);
        Assert.All(gpu.Pixels.ToArray(), p => Assert.Equal(-1, p));
        gpu.Begin(0xff000001);
        tex.Dispose();
        Assert.Throws<ObjectDisposedException>(() => gpu.Draw(tex, At(1, 1)));
        gpu.End();
        Assert.Equal(1, gpu.Pixels[0] & 255);
        Assert.Equal(0, gpu.DrawCalls);
    }

    [Fact]
    public void PresentsToAHiddenWindowWithoutReadingTheFrame()
    {
        using var form = new Form { ClientSize = new(64, 64), ShowInTaskbar = false };
        using var gpu = new SpriteRenderer2D(64, 64, ShaderDriver.Warp);
        gpu.Begin();
        gpu.End();
        gpu.Present(form.Handle, false);
        gpu.Begin(0xff223344);
        gpu.End();
        gpu.Present(form.Handle, false);
        Assert.Equal(0x223344, gpu.Pixels[0] & 0xffffff);
    }
}
