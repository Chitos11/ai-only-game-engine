using Engine.Core;
using Engine.TwoD;
using System.Numerics;

namespace Driftloom;

public sealed partial class Loom
{
    void Hazards()
    {
        foreach (var part in Pieces)
        {
            if (!part.Body.Enabled) continue;
            if (part.Kind == "guard") Watch(part);
            if (part.Kind != "spike") continue;
            var s = part.Info;
            int phase = (int)(Now % s.Travel);
            s.Alert = phase >= s.Travel * 2 / 3 ? 2 : phase >= s.Travel / 2 ? 1 : 0;
            var diff = Vector3.Abs(part.P - P);
            if (s.Alert == 2 && !Protected && diff.Y < 1.25f && diff.X < part.Size.X / 2 + .3f &&
                diff.Z < part.Size.Z / 2 + .3f)
                Recover(false);
        }
    }

    bool Protected => S.Shield.Remaining(Now) > 0;

    public bool Sees(Piece eye)
    {
        var d = P - eye.P;
        return !Protected && d.LengthSquared() < 81 && (eye.Info.Alert == 1 || d.Z > 0) &&
            Space.Raycast(eye.P, d, "solid") == null;
    }

    void Watch(Piece eye)
    {
        var ai = eye.Info;
        // After a failed search, turn away, then walk back to the patrol
        // line before trying to acquire the same target again.
        if (ai.Alert == 2 && --ai.Phase > 0)
        {
            eye.Body.Velocity = default;
            return;
        }
        if (ai.Alert == 2) { ai.Alert = 0; ai.Phase = 36; }
        bool returning = ai.Alert == 0 && ai.Phase > 0;
        if (returning) ai.Phase--;
        if (!returning && Sees(eye))
        {
            if (Vector3.DistanceSquared(P, eye.P) < 1.1f)
            {
                Recover(true);
                Search(ai);
                return;
            }
            if (ai.Alert != 1)
            {
                Sound(Cue.Alert);
                ai.Alert = 1;
                ai.Phase = 0;
            }
            if (ai.Phase-- <= 0 || Vector3.DistanceSquared(eye.P, ai.Aim) < .02f)
            {
                if (!NextPoint(eye, P, out var aim))
                {
                    Search(ai);
                    return;
                }
                ai.Aim = aim;
                ai.Phase = 6;
            }
        }
        else if (ai.Alert == 1)
        {
            Search(ai);
            return;
        }
        else
        {
            var goal = ai.Reverse ? ai.From : ai.To;
            if (Vector3.DistanceSquared(eye.P, goal) < .01f)
            {
                ai.Reverse = !ai.Reverse;
                goal = ai.Reverse ? ai.From : ai.To;
            }
            ai.Aim = goal;
            if (Math.Abs(eye.P.Z - goal.Z) > .2f && NextPoint(eye, goal, out var next)) ai.Aim = next;
        }
        var delta = ai.Aim - eye.P;
        float speed = ai.Alert == 1 ? 3.65f : Vector3.Distance(ai.From, ai.To) * TickRate / ai.Travel;
        eye.Body.Velocity = delta.LengthSquared() <= speed * speed * DeltaSeconds * DeltaSeconds ?
            delta * TickRate : Vector3.Normalize(delta) * speed;
        Space.Move(eye.Id, DeltaSeconds);
    }

    static void Search(Part ai)
    {
        ai.Alert = 2;
        ai.Phase = 24;
        ai.Reverse = true;
    }

    // Project the gallery, omitting everything below its floor. The route is
    // temporary. Only the next steering target survives a simulation tick.
    public bool NextPoint(Piece eye, Vector3 target, out Vector3 aim)
    {
        static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
        aim = default;
        var grid = new World();
        var walls = CollisionSpace2D.Create(grid, new CollisionLayer2D("walker", ["wall"], []),
            new CollisionLayer2D("wall", [], []));
        var source = Flat(eye.P);
        var goal = Flat(target);
        grid.Spawn("walker").Add(new CollisionBody2D(source, "walker", new Vector2(.7f)));
        foreach (var p in Pieces)
        {
            if (!p.Body.Enabled || p.Kind is not ("wall" or "crate") || p.Top <= 1) continue;
            grid.Spawn(p.Id).Add(new CollisionBody2D(Flat(p.P), "wall", Flat(p.Size)));
        }
        var finder = new Pathfinder2D(11, Level.Length - 47, 1, new(-5.5f,-Level.Length-3.5f));
        PathWalk2D path = default;
        var result = finder.Find(walls, "walker", goal, ref path);
        if (!result.Found) return false;
        var point = path.Remaining.Length == 0 ? goal : path.Remaining[0];
        aim = new(point.X, eye.P.Y, point.Y);
        return true;
    }
}
