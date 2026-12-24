using Engine.Core;

namespace Starter;

internal static class Effects
{
    public static void Burst(Treasure state, RandomStreams random, int count)
    {
        var palette = random.GetStream("loot");
        for (int i = 0; i < count; ++i)
        {
            state.Hue = palette.NextInt(0, 360);
            state.Particles++;
        }
    }
}
