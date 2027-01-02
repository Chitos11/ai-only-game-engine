// Shared by the CI probe and the on-device DesktopCheck. Count each pixel once.
internal sealed record ScenePixels(int ComparedPixels, int DifferentPixels, int MaxDifference, bool Pass)
{
    public const int Size = 193;

    public static ScenePixels CompareShadow(ReadOnlySpan<byte> actual, ReadOnlySpan<byte> expected)
    {
        if (expected.Length != Size * Size * 4 || actual.Length != expected.Length)
            throw new ArgumentException("Expected two 193 by 193 RGBA frames.");
        int different = 0, maximum = 0;
        for (int i = 0; i < actual.Length; i += 4)
        {
            int delta = 0;
            for (int j = i; j < i+4; j++)
                delta = Math.Max(delta, Math.Abs(actual[j] - expected[j]));
            if (delta > 2) different++;
            maximum = Math.Max(maximum, delta);
        }
        return new(Size*Size, different, maximum, different <= Size*Size / 200);
    }

    public static ScenePixels CompareSwatches(byte[] rgba)
    {
        if (rgba.Length != 300*205*4) throw new ArgumentException("Unexpected swatch frame size.");
        int different = 0, maximum = 0;
        void Compare(int pixel, int red, int green, int blue)
        {
            int i = 4 * pixel;
            int delta = Math.Max(Math.Abs(rgba[i] - red), Math.Max(Math.Abs(rgba[i+1] - green), Math.Abs(rgba[i+2] - blue)));
            if (delta != 0) different++;
            maximum = Math.Max(maximum, delta);
        }
        for (int i = 0; i < 600; i++)
            Compare(300 * (i / 30 * 10 + 5) + i % 30 * 10 + 5, (1-i%2)*255, i%2*255, 0);
        for (int i = 0; i < 1500; i++)
            Compare(60000+i, i%8 * 30, 100, 250);
        return new(2100, different, maximum, different == 0);
    }
}
