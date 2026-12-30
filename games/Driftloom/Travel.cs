using System.Numerics;
using Engine.Core;
using Engine.ThreeD;

namespace Driftloom;

[Flags]
public enum Cue { Jump = 1, Land = 2, Thread = 4, Rail = 8, Alert = 16, Return = 32 }

public sealed partial class Loom
{
    // Exact single-precision constants in both builds. Yaw is part of the replay.
    static readonly Vector3[] Compass =
    [
        new(0,0,-1), new(.38268343f,0,-.9238795f), new(.70710677f,0,-.70710677f), new(.9238795f,0,-.38268343f),
        new(1,0,0), new(.9238795f,0,.38268343f), new(.70710677f,0,.70710677f), new(.38268343f,0,.9238795f),
        new(0,0,1), new(-.38268343f,0,.9238795f), new(-.70710677f,0,.70710677f), new(-.9238795f,0,.38268343f),
        new(-1,0,0), new(-.9238795f,0,-.38268343f), new(-.70710677f,0,-.70710677f), new(-.38268343f,0,-.9238795f)
    ];
    public Vector3 Forward => Compass[S.Yaw];
    public Vector3 Focus => P + Vector3.UnitY * .32f;
    public Camera3D Camera()
    {
        var focus = Focus;
        // Retract on the way down, before the near ledge crosses the sight line.
        float reach = Math.Clamp(1.05f + (P.Y + 1.15f) * 3.1f, 1.05f, S.Distance);
        var offset = Vector3.Normalize(-Forward + Vector3.UnitY * (.20f + S.Tilt * .21f)) * reach;
        var hit = Space.CastSphere(focus, .18f, offset, "solid");
        float ratio = hit == null ? 1 : Math.Max(.001f, hit.Value.Fraction - .015f / reach);
        return new(focus + offset * ratio, focus, Vector3.UnitY, near: .035f);
    }

    public void Sound(Cue cue) => S.Sounds |= (int)cue;

    protected override void Update(Intent input)
    {
        var s = S;
        s.Sounds = 0;
        if (InMenu(input)) return;
        Clock.ScalePercent = s.Paused ? 0 : 100;
        if (Clock.Advance() == 0) return;
        Turn(input);
        Choose(input);
        Carriers();
        Walk(input);
        Hazards();
        if (s.Selected != null && !Pieces.Any(p => p.Id == s.Selected && Eligible(p))) s.Selected = null;
        Collect();
    }

    void Turn(Intent input)
    {
        var s = S;
        if (input.Turn == 0 && input.Look == 0 && input.Zoom == 0) { s.TurnWait = 0; return; }
        if (s.TurnWait > 0) { s.TurnWait--; return; }
        s.TurnWait = 7 - T.Speed * 2;
        s.Yaw = (s.Yaw + Math.Sign(input.Turn) + 16) % 16;
        s.Tilt = Math.Clamp(s.Tilt + Math.Sign(input.Look) * (T.Invert ? -1 : 1), 0, 4);
        s.Distance = Math.Clamp(s.Distance + Math.Sign(input.Zoom), 3, 9);
    }

    void Walk(Intent input)
    {
        var s = S;
        bool grounded = s.Grounded;
        int x = Math.Sign(input.X), z = Math.Sign(input.Z);
        Vector3 d = default;
        if (x != 0 || z != 0)
        {
            int step = x == 0 ? (z > 0 ? 0 : 8) : x * (4 - 2 * z);
            s.Facing = (s.Yaw + step + 16) % 16;
            d = Compass[s.Facing] * Level.Speed;
            s.Steps++;
        }
        float vy = Hero.Velocity.Y - Level.Gravity * DeltaSeconds;
        if (input.Jump && !s.Held && (grounded || s.Grace > 0))
        {
            vy = Level.Jump;
            s.Grace = 0;
            Sound(Cue.Jump);
        }
        else if (!input.Jump && vy > 3) vy = 3;
        s.Held = input.Jump;
        Hero.Velocity = new(d.X, vy, d.Z);
        var move = Space.Move("hero", DeltaSeconds);
        s.Grounded = (move.Blocked & Contact3D.Down) != 0;
        s.Support = s.Grounded ? move.Vertical?.Entity : null;
        if (s.Grounded)
        {
            s.Grace = 3;
            if (!grounded)
            {
                Sound(Cue.Land);
                s.Dust.Start(Now, 10);
            }
            if (s.Support != null)
            {
                var floor = Get(s.Support);
                if (floor.Kind == "floor" && Math.Abs(P.X - floor.P.X) < floor.Size.X / 2 - .6f &&
                    Math.Abs(P.Z - floor.P.Z) < floor.Size.Z / 2 - .6f)
                    s.Safe = P;
            }
        }
        else if (!grounded && s.Grace > 0) s.Grace--;
        if (P.Y < -6 || Math.Abs(P.X) > 32 || Math.Abs(P.Z) > Level.Length + 16) Recover(false);
    }

    void Recover(bool caught)
    {
        if (caught) T.Caught++; else T.Falls++;
        Space.Teleport("hero", S.Safe);
        Hero.Velocity = default;
        S.Shield.Start(Now, 60);
        S.Grounded = true;
        S.Grace = 3;
        S.Selected = S.Support = null;
        Sound(Cue.Return);
    }

    void Collect()
    {
        foreach (var item in Pieces)
        {
            if (!item.Body.Enabled || item.Kind is not ("thread" or "reel" or "gate")) continue;
            if (Vector3.DistanceSquared(P, item.P) > 1.65f) continue;
            if (item.Kind == "gate")
            {
                if (S.Required != 2) continue;
                T.Extra += S.Extra;
                RequestScene(Level.Next);
                return;
            }
            if (item.Kind == "thread") S.Required++; else S.Extra++;
            item.Body.Enabled = false;
            S.Spark = item.P;
            S.Burst.Start(Now, 18);
            Sound(Cue.Thread);
        }
    }
}
