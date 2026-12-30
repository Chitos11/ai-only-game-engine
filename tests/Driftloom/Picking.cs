using System.Numerics;
using Engine.Gpu;
using System.Drawing;
using Driftloom;

partial class Probe
{
    static void Picking()
    {
        var g = Start();
        g.Space.Teleport("hero", new(0,.8f,-19));
        var rail = g.Get("shuttle");
        var camera = g.Camera();
        Check(camera.TryProject(rail.P, 960, 540, out var pixel), "projection");
        var cursor = new Vector2(pixel.X, pixel.Y);
        Check(g.Pick(cursor) == rail.Id && g.Pick(new(3,3)) == "", "click / empty");
        foreach (var size in new Size[] { new(1280,720), new(800,800), new(600,960) })
        {
            float scale = Math.Min(size.Width / 960f, size.Height / 540f);
            PointF point = new((cursor.X-480)*scale+size.Width/2, (cursor.Y-270)*scale+size.Height/2);
            var local = WindowCoordinates.Pointer(point, size, size * 2, new(960,540));
            Check(local != null && g.Pick(new(local.Value.X, local.Value.Y)) == rail.Id, "resized " + size);
        }
        g.Step(new(Pick: rail.Id));
        Check(g.S.Selected == rail.Id, "select");
        g.Step(new(Pick: ""));
        Check(g.S.Selected == null, "blank clears");
        g.Step(new(Cycle:true));
        Check(g.S.Selected == rail.Id, "cycle");
        g.Step(new(Cycle:true));
        Check(g.S.Selected == "wing", "second choice");
        var behind = g.Get("wing");
        g.Space.Teleport(behind.Id, rail.P + (rail.P - camera.Position) * .55f);
        Check(g.Pick(cursor) == rail.Id, "near wins");
        g.Space.Teleport(behind.Id, behind.Info.From);
        g.Step(new(Pick:rail.Id));
        g.Space.Teleport("screen",new(3,1.7f,-21));
        g.Step(new(Pick:rail.Id, Use:true));
        Check(g.Pick(cursor) == "" && g.S.Selected == null && !rail.Info.Active, "wall");
        g.Space.Teleport("screen",new(-5,1.7f,-3.4f));
        g.Step(new(Pick:rail.Id));
        rail.Body.Enabled = false;
        g.Step(default);
        Check(g.S.Selected == null, "gone");
        rail.Body.Enabled = true;
        g.Space.Teleport("hero",new(0,.8f,0));
        g.Step(new(Pick:rail.Id));
        Check(g.S.Selected == null, "range");

        g.Space.Teleport("hero",new(0,.8f,-19));
        g.Step(new(Cycle:true, Use:true));
        Check((g.S.Sounds & (int)Cue.Rail) != 0, "rail sound");
        for (int i=1; i<60; i++) g.Step(default);
        Check(rail.P == rail.Info.To && !rail.Info.Active, "docked");
        g.Space.Teleport("hero",new(0,.8f,-25));
        g.Step(default);
        g.Space.Teleport("screen",new(3,1.8f,-25));
        // Start a return while riding, with a wall across its path.
        rail.Info.Active = true;
        for (int i=0; i<60; i++) g.Step(default);
        Check(rail.P.X < 2.5f && g.P.X < 2.11f && !rail.Info.Active, "blocked return");
        Check(g.Space.OverlapBox(g.P,g.Hero.Size!.Value,[],"solid") == 0, "rider overlap");
    }
}
