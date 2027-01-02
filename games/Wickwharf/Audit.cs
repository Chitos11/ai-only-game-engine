using System.Diagnostics;
using System.Text.Json;
using Engine.Gpu;
using Engine.Rendering;

namespace Wickwharf;

// Run in a fresh directory. No network, private reflection or engine test hooks.
internal static class Audit
{
    static void Require(bool value, string message)
    {
        if (!value) throw new InvalidDataException(message);
    }

    // Travel along the open centre lane. Only turn towards a lantern after
    // passing the ends of the fences. Never consult a tape or a clock.
    static Drive Decide(Harbour g)
    {
        var s = g.State;
        if (s.Status == Phase.Title) return new(Act:true);
        if (s.Lower > 0 || s.Stun > 0) return default;
        int dx = g.Pad.X-s.X, dz = g.Pad.Z-s.Z;
        int Turn(int delta) => Math.Abs(delta) <= g.Rules.Pace/2 ? 0 : Math.Sign(delta);
        if (s.Carry >= 0)
        {
            if (Turn(dz) != 0) return new(Z:Turn(dz));
            if (Turn(dx) != 0) return new(X:Turn(dx));
            return new(Act:true);
        }
        int index = 0;
        while ((s.Delivered & (1 << index)) != 0) index++;
        var lamp = g.Lamps[index];
        if (Math.Abs(dx) < 200 && Turn(dz) != 0) return new(Z:Turn(dz));
        if (Turn(lamp.X-s.X) != 0) return new(X:Turn(lamp.X-s.X));
        if (Turn(lamp.Z-s.Z) != 0) return new(Z:Turn(lamp.Z-s.Z));
        return new(Act:true);
    }

    record Segment(int Ticks, Drive Input);

    static void Play(string source, string path, bool late, TextWriter hashes)
    {
        var game = new Harbour(source);
        var copies = new Dictionary<string, Harbour>();
        var moments = new Dictionary<string,long>();
        var tape = new List<Segment>();
        void Fork(string label)
        {
            if (copies.ContainsKey(label)) return;
            var copy = new Harbour(source);
            copy.RestoreSnapshot(game.SaveSnapshot());
            copies.Add(label,copy);
            moments.Add(label,game.Tick);
        }
        while (!game.Finished && game.Tick <= game.Rules.Seconds*Harbour.Hz)
        {
            var input = late && game.Tick > 0 ? default : Decide(game);
            if (tape.Count > 0 && tape[^1].Input == input) tape[^1] = new(tape[^1].Ticks+1, input);
            else tape.Add(new(1,input));
            game.Step(input);
            foreach (var copy in copies.Values) copy.Step(input);
            var s = game.State;
            Require(game.Free(s.X,s.Z),"Keeper intersects a wall");
            if (s.Carry >= 0 && s.Lower == 0) Fork("carry");
            if (s.Lower == 5) Fork("lower");
            if (s.Stun == 6) Fork("stun");
            if (s.Lower > 0) Require(game.Pad.Near(s.X,s.Z),"Lowering outside the pad");
            string hash = game.StateHash();
            hashes.WriteLine(hash);
            foreach (var pair in copies)
                Require(hash == pair.Value.StateHash(), $"Restore divergence at {game.Tick} after {pair.Key}");
        }
        Require(game.State.Status == (late ? Phase.Fog : Phase.Clear),"Unexpected finish");
        if (!late) Require(copies.Count == 3 && game.State.Lit == 4,"Missing restore checks");
        Console.WriteLine($"{game.State.Status} tick {game.Tick}, hits {game.State.Hits}, forks {JsonSerializer.Serialize(moments)}");
        File.WriteAllText(path,JsonSerializer.Serialize(tape,new JsonSerializerOptions(JsonSerializerDefaults.Web)
            { WriteIndented = true })+"\n");
    }

    static void Explore(string source)
    {
        var game = new Harbour(source);
        // The four cardinal steps preserve both residues modulo pace. Compute
        // the component containing the pad for every reachable residue pair.
        int speed = game.Rules.Pace;
        var connected = new bool[1801,921];
        Queue<(int x,int z)> cells = new();
        void Visit(int x, int z)
        {
            if (!game.Free(x,z) || connected[x+900,z+460]) return;
            connected[x+900,z+460] = true;
            cells.Enqueue((x,z));
        }
        for (int i=0;i<speed;i++)
        for (int j=0;j<speed;j++) Visit(game.Pad.X+i,game.Pad.Z+j);
        while (cells.TryDequeue(out var pos))
        {
            var (x,z) = pos;
            Visit(x-speed,z);
            Visit(x+speed,z);
            Visit(x,z-speed);
            Visit(x,z+speed);
        }
        foreach (var lamp in game.Lamps)
        for (int i=0;i<speed;i++)
        for (int j=0;j<speed;j++)
            Require(connected[lamp.X+i+900,lamp.Z+j+460],"Lantern unreachable from the pad");

        for (int seed = 0; seed < 30; seed++)
        {
            var random = new Random(seed);
            game = new Harbour(source);
            Drive input = default;
            for (int tick = 0; tick < 180*Harbour.Hz; tick++)
            {
                if (game.Finished) game = new Harbour(source);
                if (tick%23 == 0) input = new(random.Next(-1,2),random.Next(-1,2));
                var s = game.State;
                int carry = s.Carry;
                game.Step(input with { Act = s.Status == Phase.Title || random.Next(8)==0 });
                Require(game.Free(s.X,s.Z) && connected[s.X+900,s.Z+460],"Stuck or isolated");
                if (carry >= 0 && s.Carry < 0)
                    Require(game.Pad.Near(s.X,s.Z) && (s.Delivered & (1<<carry)) != 0,"Invalid drop");
            }
        }
        Console.WriteLine($"30 seeds x {180*Harbour.Hz} random updates, all connected");
    }

    static void Measure(string source)
    {
        var game = new Harbour(source);
        while (!game.Finished && game.State.Carry < 0) game.Step(Decide(game));
        var cpu = new Engine.ThreeD.Renderer3D(Panel.Width,Panel.Height);
        var drawing = new List<double>();
        for (int i=0;i<=7;i++)
        {
            long start = Stopwatch.GetTimestamp();
            Program.View.Draw(game,cpu);
            if (i != 0) drawing.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        drawing.Sort();
        Console.WriteLine($"CPU scene draw median {drawing[3]:F2} ms");
        var f = new Frame2D();
        f.Begin(Panel.Width,Panel.Height);
        f.Sprite("pier",new(0,0,Panel.Width,Panel.Height),new(0,0,Panel.Width,Panel.Height));
        f.End();
        using var device = new FrameDevice();
        device.RegisterScene("pier",Panel.Width,Panel.Height,r => Program.View.Draw(game,r));
        foreach (float distance in new[] {game.Rules.Shadow,0f})
        {
            game.World.SetResource(game.Rules with { Shadow=distance });
            var samples = new List<double>();
            for (int i=0;i<=5;i++)
            {
                long start = Stopwatch.GetTimestamp();
                var frame = device.Render(f);
                var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (i == 0) Console.WriteLine($"shadow {distance}, first draw {ms:F2} ms, sprite batches {frame.DrawCalls}");
                else samples.Add(ms);
            }
            samples.Sort();
            Console.WriteLine($"shadow {distance}, median incl readback {samples[2]:F2} ms");
        }
    }

    public static int Run(string output)
    {
        if (Directory.Exists(output)) throw new IOException("Choose an unused audit directory.");
        Directory.CreateDirectory(output);
        long start = Stopwatch.GetTimestamp();
        string source = File.ReadAllText(Program.Data("level"));
        _ = new Harbour(source);
        foreach (string name in Program.Models.Names) _ = Program.Models[name];
        Console.WriteLine($"Load {Stopwatch.GetElapsedTime(start).TotalMilliseconds:F2} ms");
        using (var hashes = new StreamWriter(Path.Combine(output,"ticks.txt")) { NewLine="\n" })
        {
            Play(source,Path.Combine(output,"win.json"),false,hashes);
            Play(source,Path.Combine(output,"fall.json"),true,hashes);
        }
        Explore(source);
        Measure(source);
        return 0;
    }
}
