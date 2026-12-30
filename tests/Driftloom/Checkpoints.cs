using Driftloom;
using System.Numerics;

partial class Probe
{
    static void SafeReturn(bool guard)
    {
        var g = Start("port");
        if (!guard) g.Get("eye").Body.Enabled = false;
        g.Space.Teleport("hero", new(0, 1.8f, -51));
        g.Step(default);
        var safe = g.P;
        g.Space.Teleport("hero", new(0, 1.8f, guard ? -57 : -54));
        for (int i = 0; i < 100 && g.T.Falls + g.T.Caught == 0; i++) g.Step(default);
        Check(guard ? g.T.Caught == 1 : g.T.Falls == 1, "hazard missed");
        Check(g.P == safe && g.P.Z > -53, $"unsafe recovery {g.P} wanted {safe}");
        for (int i = 0; i < 90; i++) g.Step(default);
        Check(g.T.Falls + g.T.Caught == 1 && g.P == safe && g.S.Shield.IsFinished(g.Now), "unsafe after shield");
    }

    static void Reckless()
    {
        var g = Start("dusk");
        g.Space.Teleport("hero", new(0, 1.8f, -51));
        for (int i = 0; i < 113; i++) g.Step(new(Z:1));
        Check(g.T.Caught + g.T.Falls > 0 && g.P.Z > -65, $"straight through {g.P}");
    }

    static void Docks(bool far)
    {
        // Wait while the boat visits from the opposite end, then leaves again.
        // Include positions with only a small part of the foot on the dock.
        for (int sample = 0; sample < 15; sample++)
        {
            int i = sample <= 10 ? sample : 10 - sample;
            var g = Start("port");
            var route = g.Get("ferry").Info;
            int half = route.Travel + route.Dwell;
            if (!far) for (int t=0; t<half; t++) g.Step(default);
            var start = new Vector3(0, far ? 1.8f : .8f, far ? -50 - .1f*i : -36 + .1f*i);
            g.Space.Teleport("hero", start);
            for (int t = 0; t < 2*half; t++)
            {
                g.Step(default);
                Check(g.T.Falls == 0 && Vector3.Distance(start, g.P) < .001f,
                    $"dock {start.Z} phase {route.Phase} moved to {g.P}");
                Check(g.Space.OverlapBox(g.P,g.Hero.Size!.Value-new Vector3(.0002f),[],"solid")==0,
                    $"dock overlap {start.Z} phase {route.Phase}");
            }
            Check(route.Phase == (far ? 0 : half), "boat completed a cycle");
        }
    }
}
