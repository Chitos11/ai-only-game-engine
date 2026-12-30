using Driftloom;
using System.Numerics;

partial class Probe
{
    static void RandomWalk(int seeds)
    {
        int returns = 0, cuts = 0, snaps = 0, obstructions = 0, turns = 0;
        float maximum = 0, maximumCut = 0, maximumRelease = 0;
        for (int seed=0; seed<seeds; seed++)
        {
            var rng = new Random(seed);
            var g = Start(Loom.Rooms[1 + seed % 3]);
            Intent input = default;
            int hold = 0, outside = 0;
            for (int i=0; i<9000; i++)
            {
                if (g.Finished) g = Start();
                if (hold-- <= 0)
                {
                    hold = rng.Next(1,31);
                    int Axis() => rng.Next(-1,2);
                    bool Chance(int n) => rng.Next(n)==0;
                    input = new(Axis(), Chance(3) ? Axis() : 1, Chance(3),
                        Chance(7) ? Axis() : 0,Chance(6) ? Axis() : 0,Chance(9) ? Axis() : 0,
                        Chance(4),Chance(4));
                }
                var scene = g.Scene;
                var previous = g.Camera().Position;
                float previousLength = Vector3.Distance(previous,g.Focus);
                g.Step(input);
                if (input.Turn!=0) turns++;
                ClearCamera(g);
                var current = g.Camera().Position;
                float step = Vector3.Distance(previous,current);
                float release = Vector3.Distance(current,g.Focus)-previousLength;
                if (scene != g.Scene || (g.S.Sounds & (int)Cue.Return) != 0)
                {
                    maximumCut = Math.Max(maximumCut,step);
                    cuts++;
                }
                else
                {
                    maximum = Math.Max(maximum,step);
                    maximumRelease = Math.Max(maximumRelease,release);
                    if (step > 3)
                    {
                        snaps++;
                        var full = Vector3.Normalize(current-g.Focus)*g.S.Distance;
                        if (release < 0 && g.Space.CastSphere(g.Focus,.18f,full,"solid") != null) obstructions++;
                    }
                    Check(release <= .201f,$"camera extended {release} seed {seed} tick {i}");
                }
                input = input with { Cycle=false, Use=false };
                if ((g.S.Sounds & (int)Cue.Return) != 0) returns++;
                Vector3 p = g.P;
                if (!float.IsFinite(p.LengthSquared()) || !float.IsFinite(g.Camera().Position.LengthSquared()) ||
                    g.Space.OverlapBox(p, g.Hero.Size!.Value - new Vector3(.0002f), [], "solid") != 0)
                    throw new Exception($"invalid seed={seed} tick={i} {p} {g.Scene} {g.S.Support}");
                outside = p.Y < -1 || Math.Abs(p.X) > 12 || -p.Z > g.Level.Length + 5 || p.Z > 6 ? outside + 1 : 0;
                if (outside > 45) throw new Exception($"lost seed={seed} tick={i} {p}");
            }
            if (seed % 10 == 9) Console.WriteLine($"random {seed+1}/{seeds}");
        }
        Console.WriteLine($"random ticks={9000*seeds}, returns={returns}, turning={turns}");
        Console.WriteLine($"camera max={maximum} over3={snaps} occlusionPulls={obstructions} release={maximumRelease} cuts={cuts} maxCut={maximumCut}");
    }
}
