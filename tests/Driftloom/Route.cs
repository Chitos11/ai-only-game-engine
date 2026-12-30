using Driftloom;
using Engine.Core;
using System.Numerics;
using System.Text.Json;

partial class Probe
{
    static void Route(string plan)
    {
        bool all = plan == "all", risk = plan == "recover";
        var g = Start("title");
        var inputs = new Recording<Intent>();
        var marks = new Dictionary<string, long>();
        var checks = new List<object>();
        Loom? twin = null;
        int compared = 0, cuts = 0;
        float max = 0, reset = 0;
        var seen = new HashSet<string>();
        float Depth() => -g.P.Z;
        void Mark(string name) => marks.TryAdd(name,g.Tick);
        void Save(string name)
        {
            if (!risk || !seen.Add(name)) return;
            twin = Start("title");
            twin.RestoreSnapshot(g.SaveSnapshot());
            Check(g.StateHash() == twin.StateHash(), "restore " + name);
        }
        void Step(Intent input = default)
        {
            var camera = g.Camera().Position;
            var scene = g.Scene;
            bool byGate = g.Playing && g.S.Required == 2 && Depth() >= g.Level.Length-1.4f;
            if (byGate) Save("before");
            inputs.Append(input);
            g.Step(input);
            if (twin != null)
            {
                twin.Step(input);
                Check(twin.StateHash() == g.StateHash(), $"restore mismatch {g.Tick} {g.Scene}");
                compared++;
            }
            ClearCamera(g);
            var dist = Vector3.Distance(camera,g.Camera().Position);
            if (scene != g.Scene || (g.S.Sounds & (int)Cue.Return) != 0)
            {
                reset = Math.Max(reset,dist);
                cuts++;
            }
            else
            {
                if (dist > 1) Console.WriteLine($"camera {g.Tick} {g.P} {dist} {camera} => {g.Camera().Position}");
                max = Math.Max(max, dist);
            }
            Check(g.Tick < 5000, $"timeout {plan} {g.Scene} {g.P} {g.S.Support}");
            if (scene != g.Scene)
            {
                Mark(g.Scene!);
                if (!g.Finished) checks.Add(new { tick = g.Tick, scene = g.Scene });
                if (scene != "title") Save("after");
            }
            if (g.Hero.Velocity.Y > 3) Save("air");
            if (g.S.Support == "ferry" && g.Get("ferry").Info.Phase > 60) Save("boat");
            if (g.S.Selected != null && g.Get(g.S.Selected).Info.Active)
            {
                Mark("selected");
                Save("pull");
            }
            if (g.Pieces.Any(p=>p.Kind=="guard" && p.Info.Alert==1))
            {
                Mark("chase");
                Save("chase");
            }
        }
        void Until(Func<bool> reached, Intent input, string label, int limit = 320)
        {
            int i = 0;
            while (!reached())
            {
                Check(++i <= limit, $"{plan} {label} {g.Scene} {g.P} {g.S.Support} {g.S.Selected} {g.T.Caught}/{g.T.Falls} {g.Tick}");
                Step(input);
            }
        }
        void Go(float distance, bool jump=false) =>
            Until(()=>Depth() >= distance,new(Z:1,Jump:jump), "forward " + distance);
        void Side(float x, bool jump=false)
        {
            int dir = Math.Sign(x-g.P.X);
            Until(()=>Math.Abs(g.P.X-x)<.09f, new(X:dir,Jump:jump), "side " + x);
        }
        void Extra(int sign)
        {
            Side(sign*5.5f);
            Side(sign*9,true);
            Until(()=>g.S.Grounded,default,"spool landing");
            Side(sign*7.6f);
            Side(sign*4,true);
            Side(0);
        }
        void Bridge(string name)
        {
            Mark("candidate");
            Step(new(Cycle:true));
            Check(g.S.Selected == name,"need " + name + " got " + g.S.Selected + " at " + g.P);
            Step(new(Use:true));
            Until(()=>g.Get(name).P.X == 0,default,"bridge");
        }

        Step(new(Accept:true));
        for (int area=1; area<=3; area++)
        {
            Check(g.Level.Stage == area, "area " + area);
            if (risk && area == 1)
            {
                Until(()=>g.T.Falls != 0, new(Z:1), "fall");
                Step();
            }
            Go(7);
            Go(11,true);
            Go(15);
            int side = area == 2 ? -1 : 1;
            if (all) Extra(side);
            Go(19);
            if (area != 2) Bridge("shuttle");
            Go(35);
            if (area != 1)
            {
                var boat = g.Get("ferry");
                Until(()=>boat.Info.Phase < 15,default,"wait for boat");
                Go(38.5f);
                Until(()=>boat.Info.Phase >= 138,default,"ride");
                Go(52);
                Go(55.7f,true);
                if (risk && area == 2)
                {
                    Go(57);
                    Until(()=>g.T.Caught != 0,default,"catch");
                    Check(Depth()<53, "back before the patrol");
                }
                // Once returned, evade the patrol rather than walking
                // straight at it again when protection runs out.
                Side(4.8f);
                Go(63);
                Side(0);
                Go(64);
            }
            if (area == 3)
            {
                Go(67);
                Bridge("last");
            }
            int length = g.Level.Length;
            Go(length-11);
            if (all) Extra(-side);
            Go(length-8);
            Check(g.S.Required == 2 && g.S.Extra == (all ? 2 : 0), $"pickups {area} {g.S.Required}/{g.S.Extra}");
            if (area == 3)
            {
                Go(82);
                Go(85.8f,true);
            }
            Until(()=>g.Level.Stage != area,new(Z:1),"gate");
        }
        Check(max < 1, "camera jumped " + max);
        Check(g.Finished && g.T.Extra == (all ? 6 : 0), "complete");
        Check(!risk || g.T.Falls > 0 && g.T.Caught > 0 && seen.Count == 6, "recovery checkpoints " + string.Join(",",seen));
        checks.Add(new { tick=g.Tick, scene=g.Scene, expect = new { stage=4, required=6, extra=g.T.Extra, falls=g.T.Falls, caught=g.T.Caught } });
        using var stream = File.Create(plan + ".json");
        new Replay<Intent>(inputs.Segments.ToArray()).Write(stream);
        File.WriteAllText(plan + ".checks.json", JsonSerializer.Serialize(checks));
        File.WriteAllText(plan + ".marks.json", JsonSerializer.Serialize(marks));
        Console.WriteLine($"{plan} ticks={g.Tick} falls={g.T.Falls} caught={g.T.Caught} step={max} cuts={cuts} reset={reset} compared={compared} hash={g.StateHash()}");
    }
}
