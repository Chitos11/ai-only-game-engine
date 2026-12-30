using Driftloom;
using System.Numerics;

partial class Probe
{
    static void Rides()
    {
        var g = Start("port");
        var boat = g.Get("ferry");
        var cargo = g.Get("cargo");
        var offset = cargo.P - boat.P;
        g.Space.Teleport("hero", boat.P + new Vector3(0, 1.2f, 0));
        for (int i = 0; i < 300; i++)
        {
            g.Step(default);
            Check(g.S.Support == boat.Id && Vector3.Distance(g.P - boat.P, new(0, 1.2f, 0)) < .001f,
                $"passenger {i} {g.P} {boat.P} {g.S.Support}");
            Check(Vector3.Distance(cargo.P - boat.P, offset) < .001f, "cargo");
            if (i == 102) Check(boat.P.Z < -42, "moving");
        }
        Check(Math.Abs(boat.P.Z + 38.7f) < .001f, "round trip");
        for (int i = 0; i < 40; i++) g.Step(default);
        g.Step(new(Jump: true));
        Check(g.Hero.Velocity == new Vector3(0, 8, 0) && g.S.Support == null, "jump without momentum");

        g = Start("port");
        g.Space.Teleport("hero", new(0, .8f, -38.7f));
        g.Space.Teleport("screen", new(0, 2.9f, -44));
        for (int i = 0; i < 100; i++) g.Step(default);
        Check(g.T.Falls == 1 && g.P.Z == 0, "crush recovery");
        Check(g.Space.OverlapBox(g.P, g.Hero.Size!.Value, [], "solid") == 0, "crush overlap");
    }
}
