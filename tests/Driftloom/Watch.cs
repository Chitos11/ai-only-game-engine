using Driftloom;
using System.Numerics;

partial class Probe
{
    static void Patrol()
    {
        Loom Near(float x, float d)
        {
            var g = Start("port");
            g.Space.Teleport("eye", new(x,1.8f,-62));
            g.Space.Teleport("hero", new(x,1.8f,-d));
            g.Step(default);
            return g;
        }
        Check(Near(-2,55).Get("eye").Info.Alert == 0, "wall hides");
        Check(Near(2.5f,56).Get("eye").Info.Alert == 0, "crate hides");
        var g = Near(0,57);
        var eye = g.Get("eye");
        Check(eye.Info.Alert == 1 && (g.S.Sounds & (int)Cue.Alert) != 0, "alert");
        for (int i=0; i<90; i++) g.Step(default);
        Check(g.T.Caught == 1 && !g.S.Shield.IsFinished(g.Now), "caught once");
        g = Near(5.7f,58);
        eye = g.Get("eye");
        Check(eye.Info.Alert == 2, "no walkable goal");
        for (int i=0; i<60; i++) g.Step(default);
        Check(eye.P.X < 5.6f, "resumes patrol");

        g = Start("port");
        g.Space.Teleport("hero",new(0,1.8f,-54));
        g.Get("eye").Body.Enabled = false;
        for (int i=0; i<59; i++) g.Step(default);
        Check(g.T.Falls == 0 && g.Get("thorns").Info.Alert == 1, "warning");
        g.Step(default);
        Check(g.T.Falls == 1, "spikes");
    }
}
