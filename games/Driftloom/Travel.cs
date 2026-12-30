using System.Numerics;
using Engine.Core;
using Engine.ThreeD;

namespace Driftloom;

[Flags]
public enum Cue { Jump = 1, Land = 2, Thread = 4, Rail = 8, Alert = 16, Return = 32 }

public sealed partial class Loom
{
    // One turn is 192 steps. Keep even intermediate headings reproducible
    // without relying on platform-specific trigonometry during simulation.
    public const int FullTurn = 192;
    const int Quarter = FullTurn / 4;
    static readonly float[] Sine =
    [
        0f, 0.0327190828f, 0.0654031292f, 0.0980171403f, 0.1305261922f, 0.1628954734f, 0.195090322f,
        0.227076263f, 0.2588190451f, 0.2902846773f, 0.3214394653f, 0.3522500479f, 0.3826834324f, 0.4127070298f,
        0.4422886902f, 0.4713967368f, 0.5f, 0.5280678507f, 0.555570233f, 0.5824776969f, 0.608761429f,
        0.6343932842f, 0.6593458151f, 0.683592302f, 0.7071067812f, 0.7298640727f, 0.7518398075f, 0.7730104534f,
        0.7933533403f, 0.8128466846f, 0.8314696123f, 0.8492021815f, 0.8660254038f, 0.8819212643f, 0.8968727415f,
        0.9108638249f, 0.9238795325f, 0.9359059268f, 0.9469301295f, 0.9569403357f, 0.9659258263f, 0.9738769793f,
        0.9807852804f, 0.9866433321f, 0.9914448614f, 0.9951847267f, 0.9978589232f, 0.9994645875f, 1f
    ];
    static float Sin(int phase)
    {
        phase %= FullTurn;
        int k = phase % (2 * Quarter);
        float y = Sine[k <= Quarter ? k : 2 * Quarter - k];
        return phase < 2 * Quarter ? y : -y;
    }
    static Vector3 Direction(int yaw) => new(Sin(yaw),0,-Sin(yaw+Quarter));
    public Vector3 Forward => Direction(S.Yaw);
    public Vector3 Focus => P + Vector3.UnitY * .32f;

    Vector3 OrbitDirection => Vector3.Normalize(-Forward + Vector3.UnitY * (.20f + S.Tilt * .21f));

    float Clearance(Vector3 direction)
    {
        // Below the lowest floor, retract before dropping behind its edge.
        float fall = Math.Clamp((.8f - P.Y) / 1.95f, 0, 1);
        float reach = S.Distance - (S.Distance - 1.05f) * fall;
        var hit = Space.CastSphere(Focus, .18f, direction * reach, "solid");
        return hit == null ? reach : Math.Max(.001f, hit.Value.Fraction * reach - .015f);
    }

    public Camera3D Camera()
    {
        var direction = OrbitDirection;
        float length = Math.Min(S.Arm, Clearance(direction));
        return new(Focus + direction * length, Focus, Vector3.UnitY, near: .035f);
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
        // Store recovery in the world, independent of how often frames are drawn.
        s.Arm = Math.Min(s.Arm + .20f, Clearance(OrbitDirection));
        if (s.Selected != null && !Pieces.Any(p => p.Id == s.Selected && Eligible(p))) s.Selected = null;
        Collect();
    }

    void Turn(Intent input)
    {
        var s = S;
        int speed = T.Speed;
        s.Yaw = (s.Yaw + Math.Sign(input.Turn) * speed + FullTurn) % FullTurn;
        s.Tilt = Math.Clamp(s.Tilt + Math.Sign(input.Look) * (T.Invert ? -1 : 1) * speed / 16f, 0, 4);
        s.Distance = Math.Clamp(s.Distance + Math.Sign(input.Zoom) * speed / 16f, 3, 9);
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
            s.Facing = (s.Yaw + step * (FullTurn/16) + FullTurn) % FullTurn;
            d = Direction(s.Facing) * Level.Speed;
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
                    Math.Abs(P.Z - floor.P.Z) < floor.Size.Z / 2 - .6f && CanRest())
                    s.Safe = P;
            }
        }
        else if (!grounded && s.Grace > 0) s.Grace--;
        if (P.Y < -6 || Math.Abs(P.X) > 32 || Math.Abs(P.Z) > Level.Length + 16) Recover(false);
    }

    bool CanRest()
    {
        // Reserve the whole patrol's reach, even during the two-second
        // shield, so a future turn cannot expose a checkpoint.
        foreach (var part in Pieces)
        {
            if (!part.Body.Enabled) continue;
            if (part.Kind == "spike" && Math.Abs(part.P.X-P.X) <= part.Size.X/2 + .4f &&
                Math.Abs(part.P.Z-P.Z) <= part.Size.Z/2 + .4f) return false;
            if (part.Kind != "guard") continue;
            var patrol = part.Info;
            if (patrol.Alert == 1 || Vector3.DistanceSquared(P,part.P) <= 81 ||
                P.Z >= Math.Min(patrol.From.Z,patrol.To.Z)-9 && P.Z <= Math.Max(patrol.From.Z,patrol.To.Z)+9)
                return false;
        }
        return true;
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
