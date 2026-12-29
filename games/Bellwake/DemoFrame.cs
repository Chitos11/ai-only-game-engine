using System.Drawing;
using System.Numerics;
using Engine.Rendering;
using Engine.Cli;

namespace Starter;

internal static class DemoFrame
{
    public static readonly Size Size = new(960, 600);
    public static readonly ParticleProfile Effects = new(Path.Combine(AppContext.BaseDirectory, "data", "particles.json"));
    static readonly Particle[] Scratch = new Particle[ParticleEffect.Limit];
    static readonly Color Ink = Color.FromArgb(7, 20, 37);
    static readonly Color Warning = Color.FromArgb(255, 109, 92);
    static readonly Color Gold = Color.FromArgb(255, 196, 83);
    static readonly Color Foam = Color.FromArgb(74, 230, 212);

    public static void Draw(Demo game, Frame2D frame)
    {
        frame.Begin(Size.Width, Size.Height);
        var b = game.State;
        if (game.Room.Number == 0 || game.Finished)
        {
            frame.SpriteRegion("title", new(0, 0, 960, 600));
            frame.Rectangle(new(0, 408, 960, 192), Ink);
        }
        else Arena(game, frame);
        if (b.Paused || b.Choosing)
        {
            frame.Rectangle(new(0, 0, 960, 600), Color.FromArgb(168, 0, 7, 22));
            frame.Rectangle(new(146, 102, 668, 386), Gold);
            frame.Rectangle(new(149, 105, 662, 380), Ink);
        }
    }

    static void Arena(Demo g, Frame2D frame)
    {
        var b = g.State;
        long t = g.Now;
        var shake = t < b.Shaken ? new Vector2(t % 2 == 0 ? -3 : 3, t % 3 == 0 ? 3 : -2) : default;
        Vector2 origin = new Vector2(80, 60) + shake;
        void Sprite(string name, Vector2 pos, float w, float h, bool left = false)
        {
            var p = origin + pos;
            frame.SpriteRegion(name, new(MathF.Round(p.X - w/2), MathF.Round(p.Y - h/2), w, h), flipX: left);
        }
        void Bar(float x, float y, float w, float h, float ratio, Color color)
        {
            frame.Rectangle(new(x-2, y-2, w+4, h+4), Ink);
            frame.Rectangle(new(x, y, w, h), Color.FromArgb(69, 48, 70));
            if (ratio > 0) frame.Rectangle(new(x, y, w*ratio, h), color);
        }
        void Trail(Vector2 p, Vector2 dir, float length)
        {
            for (int i = 24; i < length; i += 15)
            {
                var mark = p + dir * i;
                if (!g.Clear(p, mark)) break;
                Sprite("shot", mark, 8, 8);
            }
        }
        void Charge(Vector2 p, Vector2 direction, int reach)
        {
            var side = new Vector2(-direction.Y, direction.X);
            for (int i = 48; i <= reach; i += 32)
            {
                var tip = p + i * direction;
                if (!g.Clear(p, tip)) break;
                for (int d = 0; d <= 12; d += 3)
                {
                    var at = origin + tip - d * direction;
                    void Mark(Vector2 pos) => frame.Rectangle(new(pos.X-3, pos.Y-3, 7, 7), d < 6 ? Gold : Warning);
                    Mark(at + d * side);
                    Mark(at - d * side);
                }
            }
        }

        var room = g.Room;
        frame.Rectangle(new(0, 0, 960, 600), Ink);
        frame.SpriteRegion("floor" + room.Number, new(shake.X, shake.Y, 960, 600));
        for (int y = 0; y < Demo.Rows; y++)
            for (int x = 0; x < Demo.Columns; x++)
                if (room.Rows[y][x] == '#')
                    Sprite("block" + room.Number, new(x * 40 + 20, y * 40 + 16), 40, 48);
        if (room.Number != 4) Sprite(b.Open ? "open" : "shut", new(420, 28), 72, 80);

        foreach (var p in b.Drops) Sprite("heart", p, 38, 38);
        foreach (var f in g.Foes)
        {
            var u = f.Unit;
            if (u.Hp == 0 || u.Mode.Current != "tell") continue;
            var pos = f.Body.Center;
            if (u.Strike == "claw") Sprite("danger", pos, 126, 126);
            else if (u.Strike == "ram") Charge(pos, u.Aim, f.Spec.Kind == "bell" ? 220 : 165);
            else
            {
                Trail(pos, u.Aim, 440);
                if (f.Spec.Kind == "bell")
                {
                    var n = u.Aim;
                    for (int i = 1; i < 8; i++)
                    {
                        n = Demo.Unit(new(n.X - n.Y, n.Y + n.X));
                        if (u.Enraged || i % 2 == 0) Trail(pos, n, 110);
                    }
                }
            }
        }
        foreach (var f in g.Foes)
        {
            var u = f.Unit;
            if (u.Hp <= 0) continue;
            var p = f.Body.Center;
            bool boss = f.Spec.Kind == "bell";
            int size = boss ? 88 : 58;
            int step = (int)(t / (f.Body.Velocity == default ? 12 : 5) % 2);
            Sprite("shade", p + new Vector2(0, 14), size * .8f, 22);
            Sprite((u.Enraged ? "angry" : f.Spec.Kind) + step, p, size, size, f.Body.Velocity.X < 0);
            if (t < u.FlashUntil || b.TideAt != 0 && t - b.TideAt < 36) Sprite("halo", p, size, size);
            if (u.Mode.Current == "tell")
            {
                Vector2 at = p + origin - new Vector2(0, size/2 + 12);
                frame.Rectangle(new(at.X-3, at.Y-5, 6, 12), Gold);
                frame.Rectangle(new(at.X-3, at.Y+10, 6, 5), Warning);
                Bar(at.X-21, at.Y-12, 42, 3, (float)u.Timer.Progress(t), Gold);
            }
            if (!boss && u.Hp != f.Spec.Health)
                Bar(p.X+origin.X-16, p.Y+origin.Y+23, 32, 4, (float)u.Hp / f.Spec.Health, Warning);
        }
        var hero = g.Hero.Center;
        using (frame.Group("hero", "diver"))
        {
            Sprite("shade", hero + new Vector2(0, 17), 51, 22);
            if (g.Active(b.Roll)) Sprite("slash", hero, 56, 56);
            if (g.Active(b.Grace)) Sprite("halo", hero, 60, 60);
            if (t - b.HitAt >= 6 || t % 2 == 0)
                Sprite(g.Hero.Velocity != default && t/4%2 == 1 ? "keeper1" : "keeper0",
                    hero, 62, g.Active(b.Roll) ? 35 : 62, b.Facing.X < 0);
            if (b.Ripple.Started && t - b.Ripple.StartTick < 7)
            {
                float size = (1 + b.Ripple.At(t, 0)) * g.Reach;
                Sprite("slash", hero, size, size);
            }
        }
        foreach (var shot in b.Bolts) Sprite("shot", shot.Point, 20, 20);
        var effects = Effects.Load();
        for (int i = 0; i < b.Sparks.Count; i++)
            effects.Draw(frame, b.Sparks[i], g.Clock, 0, g.TickRate, Scratch, origin + b.Sparks[i].Position);
        frame.Rectangle(new(0, 0, 960, 54), Ink);
        frame.Rectangle(new(0, 544, 960, 56), Ink);
        if (room.Number == 4 && !b.Open && !b.Paused)
        {
            var boss = g.Foes[0];
            Bar(260, 579, 440, 10, (float)boss.Unit.Hp / boss.Spec.Health, boss.Unit.Enraged ? Warning : Gold);
        }
        Bar(39, 36, 210, 9, (float)g.Run.Hp/g.Run.Max, Foam);
    }
}
