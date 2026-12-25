using Engine.Cli;

namespace Skyway;

internal static class SkySounds
{
    public static SoundProfile<SkyGame, Drive> Create(string file) => new(file, ["core"], initial =>
    {
        int before = initial.Collected;
        return (game, emit) =>
        {
            if (game.Collected > before) emit("core");
            before = game.Collected;
        };
    });
}
