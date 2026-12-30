using System.Text.Json;
using V = System.Numerics.Vector2;
using static SDL3.SDL;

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
            if (!Visible(at, next) || !Inside(next) || age >= 119) bullets.RemoveAt(i);
            else if (V.Distance(next, p) <= 5) { Damage(); bullets.RemoveAt(i); }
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

    public object Controls(HashSet<Keycode> keys, long tick) => new {
        dx=(keys.Contains(Keycode.Right)?1:0)-(keys.Contains(Keycode.Left)?1:0),
        dy=(keys.Contains(Keycode.Down)?1:0)-(keys.Contains(Keycode.Up)?1:0),
        hit=keys.Contains(Keycode.Space), roll=keys.Contains(Keycode.LShift) };

    public void Draw(nint canvas, JsonElement s)
    {
        SetRenderDrawColor(canvas, 235, 230, 160, 255);
        RenderDebugText(canvas, 40, 14, $"HP {hp}   Wave {wave}    {status}   Arrows move   Space hit   Shift roll");
        for (int y=180; y<300; y+=8) RenderDebugText(canvas, 400, y, "#####");
        RenderDebugText(canvas, 420, 60, door ? "OPEN" : "X");
        RenderDebugText(canvas, p.X, p.Y, rolling ? "o" : "@");
        SetRenderDrawColor(canvas, 247, 115, 93, 255);
        foreach (var e in enemies.Where(e => e.Hp > 0))
            RenderDebugText(canvas, e.At.X, e.At.Y, $"{e.Kind} {e.Hp} {(e.Timer > 0 ? "!" : "")}");
        foreach (var b in bullets) RenderDebugText(canvas, b.At.X, b.At.Y, "*");
    }
}
