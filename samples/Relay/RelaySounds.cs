using Engine.Cli;

namespace Relay;

internal static class RelaySounds
{
    public static SoundProfile<RelayGame, Move> Create(string file) => new(file, ["pickup"], initial =>
    {
        int before = initial.Collected;
        return (game, emit) =>
        {
            if (game.Collected > before) emit("pickup");
            before = game.Collected;
        };
    });
}
