using Driftloom;
using Engine.Core;
using Engine.ThreeD;
using System.Numerics;

partial class Probe
{
    static string Root = "";
    static Loom Start(string scene = "dawn")
    {
        var list = SceneList.Parse(File.ReadAllText(Path.Combine(Root, "list.json")),
            name => File.ReadAllText(Path.Combine(Root, name)))!;
        return Loom.FromScenes(list, text => new Loom(text), scene);
    }

    static void Check(bool condition, string why)
    {
        if (!condition) throw new Exception(why);
    }

    static void Main(string[] args)
    {
        Root = Path.GetFullPath(args[0]);
        if (args.Length >= 3 && args[1] == "route")
        {
            foreach (string plan in args.Skip(2)) Route(plan);
            return;
        }
        if (args.Length == 3 && args[1] == "random")
        {
            RandomWalk(int.Parse(args[2]));
            return;
        }
        ReviewCases();
        Movement();
        Rides();
        Picking();
        Patrol();
        Menus();
        Reload();
        Console.WriteLine("Motion and camera passed");
    }

    static void ReviewCases()
    {
        var failures = new List<string>();
        void Run(string name, Action test)
        {
            try { test(); }
            catch (Exception e) { failures.Add(name + " " + e.Message); }
        }
        Run("spikes", () => SafeReturn(false));
        Run("sentinel", () => SafeReturn(true));
        Run("rush", Reckless);
        Run("near", () => Docks(false));
        Run("far", () => Docks(true));
        Run("yaw", Orbit);
        Run("pitch and zoom", AdjustCamera);
        Run("wall", WallReturn);
        Run("ground", ZoomRange);
        Run("play again", NewGame);
        Check(failures.Count == 0, string.Join(Environment.NewLine,failures));
    }

    static void Movement()
    {
        float Apex(int held)
        {
            var g = Start();
            float apex = 0;
            for (int i = 0; i < 32; i++)
            {
                g.Step(new(Jump: i < held));
                apex = Math.Max(apex, g.P.Y);
            }
            Check(g.S.Grounded, "land");
            return apex;
        }
        Check(Apex(1) + .5f < Apex(18), "variable jump");

        var walk = Start();
        var diagonal = Start();
        for (int i = 0; i < 12; i++)
        {
            walk.Step(new(Z: 1));
            diagonal.Step(new(1, 1));
        }
        Check(Math.Abs(walk.P.LengthXZ() - diagonal.P.LengthXZ()) < .0001f, "diagonal");
        for (int wait = 3; wait <= 4; wait++)
        {
            var g = Start();
            for (int t = 0; t < 80; t++)
            {
                g.Step(new(Z: 1));
                if (!g.S.Grounded) break;
            }
            Check(!g.S.Grounded, "walk off");
            for (int t = 1; t < wait; t++) g.Step(new(Z: 1));
            g.Step(new(Z: 1, Jump: true));
            Check(g.Hero.Velocity.Y > 0 == (wait == 3), "grace " + wait);
        }
        var seam = Start();
        for (int i = 0; i < 42; i++) seam.Step(new(Z: 1));
        Check(seam.P.Z < -6.6f && seam.S.Grounded, "seam");
        var slide = Start();
        slide.Space.Teleport("hero", new(-3, .8f, -2));
        for (int i = 0; i < 22; i++) slide.Step(new(-1, 1));
        Check(slide.P.X >= -4.11f && slide.P.X <= -4.09f && slide.P.Z < -4, "slide " + slide.P);
        foreach (string area in new[] { "dawn", "port", "dusk" })
        {
            var g = Start(area);
            foreach (var p in new Vector3[] { new(0, .8f, 0), new(-4, .8f, -3), new(1, .8f, -14) })
            for (int yaw = 0; yaw < Loom.FullTurn; yaw++)
            for (int tilt = 0; tilt < 5; tilt++)
            {
                g.Space.Teleport("hero", p);
                g.S.Yaw = yaw;
                g.S.Tilt = tilt;
                ClearCamera(g);
            }
        }
    }

    static void ClearCamera(Loom g)
    {
        var eye = g.Camera().Position;
        Check(g.Space.Raycast(g.Focus, eye - g.Focus, "solid") == null, "occluded " + eye);
        Check(g.Space.OverlapSphere(eye, .05f, [], "solid") == 0, "embedded " + eye);
    }
}

static class Extensions
{
    public static float LengthXZ(this Vector3 p) => new Vector2(p.X, p.Z).Length();
}
