using Engine.Cli;

namespace Wickwharf;

static class Bells
{
    public static SoundProfile<Harbour, Drive> Create(string path) =>
        new(path, ["lift","lower","hit","lit","fog"], initial =>
        {
            var last = Read(initial);
            return (game, emit) =>
            {
                var now = Read(game);
                if (now.Carry >= 0 && last.Carry < 0) emit("lift");
                if (now.Lit > last.Lit) emit("lower");
                if (now.Hits > last.Hits) emit("hit");
                if (now.Status != last.Status && game.Finished) emit(now.Status == Phase.Clear ? "lit" : "fog");
                last = now;
            };
        });

    static (int Carry, int Lit, int Hits, Phase Status) Read(Harbour g) =>
        (g.State.Carry, g.State.Lit, g.State.Hits, g.State.Status);
}
