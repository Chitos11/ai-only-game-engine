using System.Text.Json;
using V = System.Numerics.Vector3;
using Engine.Rendering;
using System.Drawing;
using Starter;

class Game
{
    V p;
    bool a, b, selected, won, grounded;
    int grace, falls;
    float ferry = 5, shuttle = 2;

    static bool Flag(JsonElement s, string k) => s.TryGetProperty(k,out var v) && v.GetBoolean();
    static float N(JsonElement s, string k) => s.TryGetProperty(k,out var v) ? v.GetSingle() : 0;
    static bool Touch(V v, float x, float z) => Math.Abs(v.X-x) <= 1 && Math.Abs(v.Z-z) <= 1;
    bool Floor() => (Math.Abs(p.Z) <= 4 && (p.X is >= -6 and <= 4 || p.X is >= 10 and <= 18))
                     || Touch(p,ferry,-2) || Touch(p,7,shuttle);

    public void Start(JsonElement s)
    {
        p = new(N(s,"x"), N(s,"y"), N(s,"z"));
        a = Flag(s,"a");
        b = Flag(s,"b");
        grounded = p.Y == 0 && Floor();
    }

    // MODEL

    public object Step(JsonElement input)
    {
        if (won) return State();
        bool jump = Flag(input,"jump") && (grounded || grace > 0);
        float before = ferry, old = shuttle;
        Sail();
        if (selected) shuttle = Math.Clamp(shuttle + N(input,"pull") * .1f, 2, 4);
        if (grounded && !jump)
        {
            if (Touch(p,before,-2) && p.X > 4 && p.X < 10) p.X += ferry-before;
            if (Touch(p,7,old)) p.Z += shuttle-old;
        }

        V axis = new(N(input,"dx"),0,N(input,"dz"));
        if (axis != V.Zero) p += V.Normalize(axis) * (4.8f/30);
        float from = p.Y;
        if (!jump && grounded && Floor()) p.Y = 0;
        else
        {
            if (jump) grace = 0;
            else if (grounded) grace = 3;
            else if (grace > 0) grace--;
            grounded = false;
            Fly(jump,Flag(input,"hold"));
            if (from >= 0 && p.Y <= 0 && Floor() && !jump)
            {
                grounded = true;
                p.Y = 0;
                Stop();
            }
        }
        float z = p.X == 7 ? p.Z : p.Z + (shuttle-p.Z)*(2-p.X)/(7-p.X);
        bool blocked = p.X <= 2 && Math.Abs(z) <= 1;
        selected = (selected || Flag(input,"select")) && !blocked &&
            V.Distance(p,new(7,p.Y,shuttle)) <= 12;
        a |= V.Distance(p,new(-2,0,0)) <= 1;
        b |= V.Distance(p,new(12,0,0)) <= 1;
        won = a && b && V.Distance(p,new(16,0,0)) <= 1;
        if (p.Y < -5)
        {
            p = V.Zero;
            falls++;
            grace = 0;
            Stop();
            grounded = true;
            selected = false;
        }
        return State();
    }

    object State() => new { x=p.X, y=p.Y, z=p.Z, grounded, ferry, shuttle, selected, a, b, open=a && b, won, falls };

    public object Controls(Input keys, long tick) => new {
        dx=(keys.Right?1:0)-(keys.Left?1:0),
        dz=(keys.Down?1:0)-(keys.Up?1:0),
        jump=keys.Space, hold=keys.Space,
        select=keys.E, pull=(keys.S?1:0)-(keys.W?1:0) };

    public void Draw(Frame2D frame, JsonElement state)
    {
        frame.Text($"Threads {(a?1:0)+(b?1:0)}/2   Falls {falls}    {(won?"Won":"Arrows move   Space jump   E select   W/S shuttle")}",
            new(0, 20, 960, 36), "Segoe UI", 18, Color.White);
        frame.Rectangle(new(68, 162, 320, 256), Color.SlateGray);
        frame.Rectangle(new(580, 162, 256, 256), Color.SlateGray);
        frame.Rectangle(new(228+32*ferry, 194, 64, 64), Color.SkyBlue);
        frame.Rectangle(new(452, 258+32*shuttle, 64, 64), selected ? Color.Gold : Color.Teal);
        if (!a) frame.Rectangle(new(188, 282, 16, 16), Color.Yellow);
        if (!b) frame.Rectangle(new(636, 282, 16, 16), Color.Yellow);
        frame.Rectangle(new(756, 274, 32, 32), a && b ? Color.Lime : Color.Maroon);
        frame.Rectangle(new(252+32*p.X, 282+32*p.Z-32*p.Y, 16, 16), Color.White);
    }
}
