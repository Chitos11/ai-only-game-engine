using System.Numerics;
using System.Text.Json;
using Engine.TwoD;
using Starter;

internal static partial class Probe
{
    static Demo Isolate(string kind, Vector2 where, out Opponent foe, bool split = false)
    {
        var g = Load(0, "quay");
        if (split)
        {
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText("data/quay.json"))!;
            node["resources"]!["bell.room"]!["rows"]![5] = "####################";
            g = new Demo(node.ToJsonString());
        }
        foe = g.Foes.First(f => f.Spec.Kind == kind);
        foreach (var f in g.Foes) if (f.Id != foe.Id) f.Unit.Hp = 0;
        g.Space.Teleport(foe.Id, where);
        return g;
    }

    static void Cases()
    {
        Combat();
        Audio();
        RestartSettings();
        var room = Load(0, "quay");
        foreach (var f in room.Foes) f.Unit.Hp = 0;
        room.Step(default);
        Check(!room.State.Open && room.Foes.Any(f => f.Unit.Hp > 0), "keep the gate shut for the second tide");
        var g = Isolate("eye", new(100, 100), out var shooter);
        void Incoming()
        {
            g.State.Bolts.Add(new(g.Hero.Center, Vector2.Zero, 1, g.Now + 100));
            g.Step(default);
        }
        g.Step(new(Roll: true));
        int health = g.Run.Hp;
        Check(g.Active(g.State.Roll), "roll starts immediately");
        while (g.Now < g.RollTicks) Incoming();
        Check(g.Run.Hp == health, "last protected roll tick");
        Incoming();
        Check(g.Run.Hp == health - 1 && g.Active(g.State.Grace), "first vulnerable tick");
        long ends = g.Now + g.Rules.Grace;
        int still = (int)g.Now;
        g.Step(new(Attack: true));
        Check(g.Now == still && g.State.PendingAttack, "input during hit stop");
        byte[] frozen = g.SaveSnapshot();
        var twin = Load(0, "quay");
        twin.RestoreSnapshot(frozen);
        for (int i = 0; i < 3; i++)
        {
            g.Step(default);
            twin.Step(default);
            Check(g.StateHash() == twin.StateHash(), "buffer replay");
        }
        Check(g.Active(g.State.Blade), "execute buffered swing once");
        while (g.Now < ends - 1) Incoming();
        Check(g.Run.Hp == health - 1, "grace through end minus one");
        Incoming();
        Check(g.Run.Hp == health - 2, "grace elapsed");

        g = Isolate("eye", new(340, 180), out shooter);
        g.Space.Teleport("hero", new(340, 380));
        g.State.Bolts.Add(new(shooter.Body.Center, new(0, 250), 2, 300));
        for (int i = 0; i < 18; i++)
        {
            g.Step(default);
            Check(shooter.Unit.Mode.Current != "tell" && (g.State.Sounds & Demo.Shot) == 0, "aim behind cover");
        }
        Check(g.State.Bolts.Count == 0 && g.Run.Hp == g.Run.Max, "shot stopped by wall");

        g.Space.Teleport("hero", new(420, 180));
        g.Step(default);
        Check(shooter.Unit.Mode.Current == "tell", "aim in clear sight");
        g.Space.Teleport("hero", new(340, 380));
        for (int i = 0; i <= shooter.Spec.Tell; i++)
        {
            g.Step(default);
            Check((g.State.Sounds & Demo.Shot) == 0 && g.State.Bolts.Count == 0, "cancel shot after taking cover");
        }

        g = Isolate("claw", new(340, 180), out var hunter);
        g.Space.Teleport("hero", new(340, 380));
        float detour = 0;
        for (int i = 0; i < 150; i++)
        {
            g.Step(default);
            detour = Math.Max(detour, Math.Abs(hunter.Body.Center.X - 340));
        }
        Check(detour >= 32 && g.Run.Hp < g.Run.Max, "round the pillar");
        g = Isolate("claw", new(420, 100), out hunter, split: true);
        var patrol = new HashSet<Vector2>();
        for (int i = 0; i < 200; i++)
        {
            g.Step(default);
            if (i >= 120) patrol.Add(hunter.Body.Center);
        }
        Check(patrol.Count >= 10 && hunter.Body.Center.Y < 200, "patrol the reachable shore");

        g = Isolate("claw", new(420, 380), out hunter);
        g.Run.Hp = hunter.Unit.Hp = 1;
        g.State.Bolts.Add(new(g.Hero.Center, default, 1, 300));
        g.Step(new(Attack: true));
        Check(g.Finished && !g.Run.Won && g.Run.Defeated == 1, "simultaneous death loses");

        g = Load();
        g.Step(new(Confirm: true));
        g.Step(new(Pause: true));
        for (int i = 0; i < 30; i++) g.Step(new(X: 1));
        Check(g.Now == 0 && g.State.Paused, "pause freezes combat");
        g.Step(new(Navigate: -1, Confirm: true));
        g.Step(new(Navigate: -1, Confirm: true));
        Check(g.Run.Language != 0 && g.Run.Volume == 4, "options");
        g.Step(new(Navigate: -1, Confirm: true));
        Check(!g.State.Paused && g.Run.Hp == g.Run.Max, "restart");
        Console.WriteLine("timers, line of sight, walls, pathfinding, trade, options passed");
    }

    static void RestartSettings()
    {
        var game = Load();
        var session = Program.CreateSession(game, new(), _ => { });
        void Feed(Input input) => session.Step(default!, input);
        Feed(new(Pause: true));
        Feed(new(Navigate: -1, Confirm: true));
        Feed(new(Navigate: -1, Confirm: true));
        Check(session.Levels!.Master == 1 && game.Run.Language == 1, "changed options");
        session.Restart();
        Check(session.Levels.Master == 1, "restart at full volume");
        Check(session.Current().StateHash() == Load().StateHash(), "canonical tick zero");
        Feed(default);
        Check(session.Current().Run.Language == 1 && session.Levels.Master == 1, "first tick settings");
        Feed(new(Pause: true));
        Feed(new(Navigate: 1));
        Feed(new(Navigate: 1, Confirm: true));
        Check(session.Levels.Master == 0, "mute after restart");
        session.Restart();
        session.Restart();
        Check(session.Levels.Master == 0, "mute through repeated restart");
        Feed(new(Confirm: true));
        Check(session.Current().Run.Language == 1 && session.Levels.Master == 0, "carry into first room");
        var copy = Load();
        copy.RestoreSnapshot(session.Current().SaveSnapshot());
        var resumed = Program.CreateSession(copy, null, _ => { });
        Check(resumed.Levels!.Master == 0 && resumed.Current().Run.Language == 1, "restored settings");
    }

    static void Audio()
    {
        var live = Load();
        var session = Program.CreateSession(live, null, _ => { });
        void Feed(Input input) => session.Step(default!, input);
        Check(session.Levels!.Master == .75f && session.Music!() == null, "initial audio");
        Feed(new(Confirm: true));
        Check(session.Music!() == "current", "room loop");
        Feed(new(Pause: true));
        Feed(new(Navigate: 1));
        Feed(new(Navigate: 1, Confirm: true));
        Check(session.Levels.Master == 1, "volume applied");
        Feed(new(Confirm: true));
        Check(session.Levels.Master == 0, "mute");
        var resumed = Load();
        resumed.RestoreSnapshot(live.SaveSnapshot());
        session.Replace!(resumed, new());
        Check(session.Levels.Master == 0 && session.Music() == "current", "resume muted room");
        var boss = Load(0, "belfry");
        resumed.RestoreSnapshot(boss.SaveSnapshot());
        session.Replace(resumed, new());
        Check(session.Levels.Master == .75f && session.Music() == "depths", "resume boss music");
    }

    static void Replay(string file, string digest)
    {
        var live = Load();
        Demo? copy = null;
        long elapsed = 0;
        using var hashes = new StreamWriter(digest, false, new System.Text.UTF8Encoding(false)) { NewLine = "\n" };
        var points = new HashSet<string>();
        void Restore(string name)
        {
            if (!points.Add(name)) return;
            copy = Load();
            copy.RestoreSnapshot(live.SaveSnapshot());
            Check(live.StateHash() == copy.StateHash(), name);
        }
        foreach (var segment in JsonSerializer.Deserialize<Segment[]>(File.ReadAllText(file), Json)!)
        for (int i = 0; i < segment.Ticks; i++)
        {
            var was = live.Scene;
            bool enraged = live.Foes.Any(f => f.Unit.Enraged);
            if (live.State.Choosing)
            {
                Restore("offer");
                if (segment.Input.Confirm) Restore("leaving");
            }
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            live.Step(segment.Input);
            elapsed += System.Diagnostics.Stopwatch.GetTimestamp() - start;
            copy?.Step(segment.Input);
            var hash = live.StateHash();
            hashes.WriteLine(hash);
            if (copy != null) Check(hash == copy.StateHash(), $"restore mismatch at {live.Tick}");
            if (live.Tick == 75) Restore("fight");
            if (was != live.Scene && was != "title") Restore("entered");
            if (!enraged && live.Foes.Any(f => f.Unit.Enraged)) Restore("phase");
        }
        Check(live.Finished && live.Run.Won && points.Count == 5, "missing snapshot checkpoint");
        var meanUs = elapsed * 1e6 / System.Diagnostics.Stopwatch.Frequency / live.Tick;
        Console.WriteLine($"restored all checkpoints through tick {live.Tick}, mean Step {meanUs:F3} us");
    }
}
