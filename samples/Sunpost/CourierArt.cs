using System.Drawing;

namespace Sunpost;

/// <summary>Original palette sprites. Frames 0..3 form a run cycle, frame 4 is airborne.</summary>
internal static class CourierArt
{
    public static byte[] Rgba()
    {
        string[] coat =
        [
            "        kk    kk    ",
            "        kwk  kwk    ",
            "        kwk kwwk    ",
            "        kwwwwwwkk   ",
            "       kwwwwwwwwwk  ",
            "       kwwwwwwkwk   ",
            "       kwswwwwkwkk  ",
            "        kwwwwwwwk   ",
            "     kkkkrrrrrrk    ",
            "   krrrkkkoookk     ",
            "   kkkkkyykookwk    ",
            "       kyckkkokk    ",
            "       kcckbbbk     ",
            "        kkbbbbk     "
        ];
        string[][] legs =
        [
            ["        kbbkbbk     ","        kwwkwwk     ","        kkkkkkk     "],
            ["       kbbkkbbk     ","      kwwk  kwwk    ","      kkkk  kkkk    "],
            ["         kbbbbk     ","         kwwkkk     ","         kkkk       "],
            ["        kbbkbbbk    ","       kwwk kwwk    ","       kkkk kkkk    "],
            ["      kkkbbkkbbkk   ","      kwwwk  kwwk   ","      kkkkk  kkkk   "]
        ];
        var palette = new Dictionary<char, Color>
        {
            ['k'] = Color.FromArgb(38, 30, 62), ['w'] = Color.FromArgb(255, 250, 213),
            ['s'] = Color.FromArgb(251, 165, 130), ['r'] = Color.FromArgb(245, 64, 68),
            ['o'] = Color.FromArgb(251, 123, 62), ['b'] = Color.FromArgb(65, 66, 113),
            ['y'] = Color.FromArgb(255, 211, 89), ['c'] = Color.FromArgb(171, 80, 59)
        };
        var pixels = new byte[100 * 20 * 4];
        for (int frame = 0; frame < 5; frame++)
        {
            string[] rows = [.. coat, .. legs[frame]];
            for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                if (palette.TryGetValue(rows[y][x], out var color))
                {
                    int i = ((y + (frame == 2 ? 2 : 3)) * 100 + frame * 20 + x) * 4;
                    pixels[i] = color.R;
                    pixels[i + 1] = color.G;
                    pixels[i + 2] = color.B;
                    pixels[i + 3] = color.A;
                }
        }
        return pixels;
    }
}
