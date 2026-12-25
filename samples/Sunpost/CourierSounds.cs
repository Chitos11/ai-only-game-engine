using Engine.Cli;

namespace Sunpost;

internal static class CourierSounds
{
    public static SoundProfile<CourierGame, Control> Create(string file) => new(file, ["letter"], initial =>
    {
        int before = initial.Taken;
        return (game, emit) =>
        {
            if (game.Taken > before) emit("letter");
            before = game.Taken;
        };
    });
}
