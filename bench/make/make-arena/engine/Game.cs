using System.Text.Json;
using V = System.Numerics.Vector2;
using Engine.Rendering;
using System.Drawing;
using Starter;

class Game
{
    class Enemy(string kind, V position, int hp)
    {
        public string Kind = kind;
        public int Hp = hp, Timer;
        public V At = position, Aim;
    }

    V p, facing = V.UnitX, direction;
    int hp, wave, sleep, roll, rest, invincible, strike;
    bool door, rolling;
    string status = "playing";
    List<Enemy> enemies = [];
    readonly List<(V At, V Velocity, int Age)> bullets = [];

    static int I(JsonElement s, string key, int value = 0) => s.TryGetProperty(key, out var n) ? n.GetInt32() : value;
    static bool Press(JsonElement s, string key) => s.TryGetProperty(key, out var b) && b.GetBoolean();
    static V Unit(V v) => v == V.Zero ? v : V.Normalize(v);

    public void Start(JsonElement s)
    {
        p = new(I(s, "x", 420), I(s, "y", 420));
        hp = I(s, "hp", 22);
        wave = I(s, "wave", 1);
        sleep = I(s, "sleep");
        if (s.TryGetProperty("bullets", out var shots))
            foreach (var b in shots.EnumerateArray())
                bullets.Add((new(I(b,"x"), I(b,"y")), new V(I(b,"dx"), I(b,"dy")) * (190f / 30), I(b,"age")));
        enemies = [new("claw", new(160,120),10), new("eye", new(640,120),8)];
        if (s.TryGetProperty("enemies", out var list))
            enemies = list.EnumerateArray().Select(e => new Enemy(e.GetProperty("kind").GetString()!,
                new(I(e,"x"), I(e,"y")), I(e,"hp"))).ToList();
    }

    // MODEL

    void Damage()
    {
        if (rolling || invincible > 0) return;
        hp = Math.Max(0, hp - 2);
        invincible = 32;
    }

    void Fight(JsonElement input)
    {
        if (strike <= 0 && Press(input,"hit"))
        {
            foreach (var e in enemies)
                if (V.Distance(e.At, p) <= 78 && Visible(e.At, p)) e.Hp = Math.Max(0, e.Hp - 2);
            strike = 14;
        }
        for (int i = bullets.Count - 1; i >= 0; i--)
        {
            var (at, velocity, age) = bullets[i];
            V next = at + velocity;
            // Stop at the first intersection with the hero's disk, not its center.
            V axis = Unit(velocity);
            float along = V.Dot(p - at, axis);
            V closest = at + axis * Math.Clamp(along, 0, velocity.Length());
            bool hit = V.Distance(closest, p) <= 5;
            if (hit)
            {
                float lateral2 = V.DistanceSquared(at + axis * along, p);
                V contact = at + axis * Math.Max(0, along - MathF.Sqrt(Math.Max(0, 25 - lateral2)));
                hit = Visible(at, contact) && Inside(contact);
            }
            if (age >= 119) bullets.RemoveAt(i);
            else if (hit) { Damage(); bullets.RemoveAt(i); }
            else if (!Visible(at, next) || !Inside(next)) bullets.RemoveAt(i);
            else bullets[i] = (next, velocity, age + 1);
        }
        foreach (var e in enemies.Where(e => e.Hp > 0))
        {
            bool seen = Visible(e.At, p);
            if (e.Kind == "claw")
            {
                if (!seen || V.Distance(e.At, p) > 46) e.At = Chase(e.At);
                if (V.Distance(e.At, p) <= 46 && Visible(e.At, p)) Damage();
            }
            else if (e.Timer < 0) e.Timer++;
            else if (e.Timer > 0)
            {
                if (--e.Timer == 0)
                {
                    if (seen) bullets.Add((e.At, e.Aim * (190f / 30), 0));
                    e.Timer = -40;
                }
            }
            else if (seen && V.Distance(e.At, p) <= 390)
            {
                e.Timer = 29;
                e.Aim = Unit(p - e.At);
            }
        }
    }

    static bool Inside(V v) => v.X >= 40 && v.X <= 760 && v.Y >= 40 && v.Y <= 440;

    public object Step(JsonElement input)
    {
        if (status != "playing") return State();
        rest--; invincible--; strike--;
        V axis = Unit(new(I(input,"dx"), I(input,"dy")));
        if (axis != V.Zero) facing = axis;
        if (rest <= 0 && sleep == 0 && Press(input,"roll"))
        {
            direction = facing;
            roll = 8;
            rest = 24;
        }
        rolling = roll > 0;
        Move(rolling ? direction * (380f / 30) : axis * (148f / 30));
        if (rolling) roll--;
        if (sleep > 0) sleep--;
        else Fight(input);
        if (enemies.All(e => e.Hp == 0))
        {
            bullets.Clear();
            if (wave == 1)
            {
                wave = 2;
                sleep = 36;
                roll = 0;
                enemies = [new("claw",new(260,360),10), new("eye",new(640,360),8)];
            }
            else door = true;
        }
        if (hp == 0) status = "lost";
        else if (door && V.Distance(p, new(420,60)) <= 38) status = "won";
        return State();
    }

    object State() => new { x=p.X, y=p.Y, hp, wave, door, status, rolling, shots=bullets.Count,
        warning=enemies.Count(e => e.Hp > 0 && e.Timer > 0),
        enemies=enemies.Select(e => new { kind=e.Kind, x=e.At.X, y=e.At.Y, hp=e.Hp }) };

    public object Controls(Input keys, long tick) => new {
        dx=(keys.Right?1:0)-(keys.Left?1:0),
        dy=(keys.Down?1:0)-(keys.Up?1:0),
        hit=keys.Space, roll=keys.Shift };

    public void Draw(Frame2D frame, JsonElement state)
    {
        frame.Rectangle(new(40, 40, 720, 400), Color.SlateGray);
        frame.Rectangle(new(400, 180, 40, 120), Color.Black);
        frame.Text($"HP {hp}   Wave {wave}    {status}   Arrows move   Space hit   Shift roll",
            new(0, 0, 800, 36), "Segoe UI", 18, Color.White);
        frame.Rectangle(new(400, 40, 40, 20), door ? Color.Lime : Color.Maroon);
        frame.Rectangle(new(p.X-9, p.Y-9, 18, 18), rolling ? Color.Gold : Color.Cyan);
        foreach (var e in enemies.Where(e => e.Hp > 0))
        {
            frame.Rectangle(new(e.At.X-10, e.At.Y-10, 20, 20), e.Kind == "claw" ? Color.Red : Color.Orange);
            frame.Text($"{e.Kind} {e.Hp} {(e.Timer > 0 ? "!" : "")}",
                new(e.At.X-55, e.At.Y-36, 110, 22), "Segoe UI", 15, Color.White);
        }
        foreach (var b in bullets) frame.Rectangle(new(b.At.X-3, b.At.Y-3, 6, 6), Color.White);
    }
}
