using System.Text.Json;
using V = System.Numerics.Vector3;
using static SDL3.SDL;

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

    public object Controls(HashSet<Keycode> keys, long tick) => new {
        dx=(keys.Contains(Keycode.Right)?1:0)-(keys.Contains(Keycode.Left)?1:0),
        dz=(keys.Contains(Keycode.Down)?1:0)-(keys.Contains(Keycode.Up)?1:0),
        jump=keys.Contains(Keycode.Space), hold=keys.Contains(Keycode.Space),
        select=keys.Contains(Keycode.E), pull=(keys.Contains(Keycode.S)?1:0)-(keys.Contains(Keycode.W)?1:0) };

    public void Draw(nint canvas, JsonElement state)
    {
        SetRenderDrawColor(canvas, 210, 230, 255, 255);
        RenderDebugText(canvas, 35, 40, $"Threads {(a?1:0)+(b?1:0)}/2   Falls {falls}    {(won?"Won":"Arrows move   Space jump   E select   W/S shuttle")}");
        void Label(float x,float y,float z,string text) => RenderDebugText(canvas,260+32*x,290+32*z-32*y,text);
        for (int z=-4; z<=4; z++)
        {
            Label(-6,0,z,"----------------------------------------");
            Label(10,0,z,"--------------------------------");
        }
        Label(ferry-1,0,-2,"[Ferry]");
        Label(6,0,shuttle,selected?"<LOOM>":"[Loom]");
        if (!a) Label(-2,0,0,"*");
        if (!b) Label(12,0,0,"*");
        Label(16,0,0,a&&b?"Open":"Gate");
        SetRenderDrawColor(canvas, 255, 193, 48, 255);
        Label(p.X,p.Y,p.Z,"@");
    }
}
