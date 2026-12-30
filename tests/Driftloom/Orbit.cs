using Driftloom;
using System.Numerics;

partial class Probe
{
    static float Radius(Loom g) => Vector3.Distance(g.Focus,g.Camera().Position);

    static void Orbit()
    {
        foreach (int speed in new[] {1,2,3})
        {
            var g = Start();
            g.T.Speed = speed;
            g.Space.Teleport("hero", new(0,.8f,-14));
            Vector2 Aim()
            {
                var d = g.Camera().Position-g.Focus;
                return Vector2.Normalize(new(d.X,d.Z));
            }
            for (int i = 0; i < 400; i++)
            {
                var a = Aim();
                g.Step(new(Turn:i<200 ? 1 : -1));
                var b = Aim();
                float angle = MathF.Acos(Math.Clamp(Vector2.Dot(a,b),-1,1))*180/MathF.PI;
                Check(angle > 0 && angle <= 6, $"turn {speed} tick {i} angle {angle}");
                ClearCamera(g);
            }
            long tick = g.Tick;
            var saved = g.SaveSnapshot();
            var twin = Start();
            twin.RestoreSnapshot(saved);
            for (int i = 0; i < 45; i++)
            {
                Intent move = new(Turn:1, Look:1, Zoom:1, Z:1);
                g.Step(move);
                twin.Step(move);
                _ = g.Camera();
                _ = g.Camera();
                Check(twin.StateHash()==g.StateHash() && twin.Camera().Position==g.Camera().Position,
                    $"camera changed on restore at {tick+i}");
            }
        }
    }

    static void AdjustCamera()
    {
        foreach (int direction in new[]{1,-1})
        {
            var g = Start();
            for (int t = 0; t < 6; t++)
            {
                var before = g.Camera().Position;
                float r = Radius(g);
                g.Step(new(Look:direction, Zoom:direction));
                float change = (Radius(g)-r)*direction;
                Check(change > 0 && change <= .201f, $"zoom jump {change}");
                float tilt = Vector3.Normalize(g.Camera().Position-g.Focus).Y - Vector3.Normalize(before-g.Focus).Y;
                Check(tilt*direction > 0 && Math.Abs(tilt) < .04f, $"tilt jump {tilt}");
            }
        }
    }

    static void WallReturn()
    {
        var g = Start();
        g.Space.Teleport("screen",new(0,1.7f,3.5f));
        g.Step(default);
        float last = Radius(g);
        Check(last < 2, "wall retraction");
        g.Space.Teleport("screen",new(-5,1.7f,-3.4f));
        for (int i=0; i<50; i++)
        {
            g.Step(default);
            float distance = Radius(g);
            Check(distance-last <= .201f && distance >= last, $"release {last} -> {distance}");
            last = distance;
            ClearCamera(g);
        }
        Check(Math.Abs(last-7)<.001f, "camera returned");
    }

    static void ZoomRange()
    {
        foreach (string room in new[] {"dawn","port","dusk"})
        for (int d=3; d<=9; d++)
        {
            var g = Start(room);
            g.S.Distance = d;
            Check(Math.Abs(Radius(g)-d)<.001f, $"{room} ground {d} measured {Radius(g)}");
            if (d != 9) continue;
            for (int i=0; i<32; i++)
            {
                g.Step(new(Jump:true));
                Check(Math.Abs(Radius(g)-9)<.001f, $"jump zoom {i} {Radius(g)}");
            }
        }
    }
}
