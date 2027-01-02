namespace Wickwharf;

internal static class RgbTests
{
    public static void Verify()
    {
        var rgba = new byte[100*100*4];
        void Expect(bool pass, string name, int top = 0, int bottom = 0)
        {
            if (SceneRgb.Measure(rgba, 100, 100, top, bottom).Pass != pass)
                throw new InvalidDataException($"Unexpected RGB verdict for {name}");
        }
        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        Expect(false, "black");
        Array.Fill(rgba, (byte)255);
        Expect(false, "white");
        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = (byte)(i/4);
        Expect(false, "alpha only");
        Array.Clear(rgba, 25*100*4, 50*100*4);
        Expect(false, "only the card has a different colour", 25, 75);
        Array.Clear(rgba, 0, 25*100*4);
        Expect(true, "visible contrast outside the card", 25, 75);
        Console.WriteLine("RGB checks rejected black, white, alpha-only and card-only images");
    }
}
