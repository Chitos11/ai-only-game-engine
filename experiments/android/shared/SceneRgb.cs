namespace Wickwharf;

// Count RGB values only. A translucent status card must not rescue an empty game surface.
internal sealed record SceneRgb(int Min, int Max, int Pixels, double NonDominant)
{
    public bool Pass => Max - Min >= 20 && NonDominant >= .05;

    public static SceneRgb Measure(byte[] rgba, int width, int height, int top = 0, int bottom = 0)
    {
        if (rgba.Length != checked(width*height*4) || top < 0 || bottom < top || bottom > height)
            throw new InvalidDataException("Invalid frame or card bounds");
        int min = 255, max = 0, count = 0, most = 0;
        var colours = new Dictionary<int, int>();
        // On screen exclude the card, its edges and the outer system-bar area.
        int marginX = bottom == 0 ? 0 : width/20;
        int marginY = bottom == 0 ? 0 : height/16;
        for (int y = marginY; y < height-marginY; y++)
        {
            if (bottom > 0 && y >= top-4 && y < bottom+4) continue;
            for (int x = marginX; x < width-marginX; x++)
            {
                int i = (y*width+x)*4;
                int r = rgba[i], g = rgba[i+1], b = rgba[i+2];
                min = Math.Min(min, Math.Min(r, Math.Min(g,b)));
                max = Math.Max(max, Math.Max(r, Math.Max(g,b)));
                int key = r<<16 | g<<8 | b;
                int frequency = colours.GetValueOrDefault(key)+1;
                colours[key] = frequency;
                most = Math.Max(most, frequency);
                count++;
            }
        }
        if (count == 0) throw new InvalidDataException("No visible game pixels");
        return new(min, max, count, (double)(count-most)/count);
    }
}
