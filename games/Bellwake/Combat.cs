using System.Numerics;
using Engine.Core;
using Engine.TwoD;
using static Engine.Core.StateRule;

namespace Starter;

internal sealed partial class Demo
{
    static readonly StateRules Modes = new("hunt",
        On("hunt", "warn", "tell"), On("tell", "charge", "rush"),
        On("tell", "wait", "rest"), On("rush", "wait", "rest"), On("rest", "ready", "hunt"));

    public const int Swing = 1, Hurt = 2, Dodge = 4, Pickup = 8, Door = 16, Roar = 32, Shot = 64, Impact = 128;
    public bool Active(TickTimer t) => t.Started && !t.IsFinished(Now);
    public static Vector2 Unit(Vector2 v) => v.LengthSquared() > .0001f ? Vector2.Normalize(v) : Vector2.UnitY;
    public bool Clear(Vector2 from, Vector2 to) => Space.Raycast(from, to - from, "wall") == null;

    protected override void Update(Input input)
    {
        if (Tick == 0 && input.StartOptions is { } settings)
        {
            Run.Volume = Math.Clamp(settings.Volume, 0, 4);
            Run.Language = settings.Language & 1;
        }
        var b = State;
        b.Sounds = 0;
        bool title = Room.Number == 0;
        if (input.Pause && !b.Choosing)
        {
            b.Paused = !b.Paused;
            b.Cursor = 0;
        }
        Clock.ScalePercent = b.Paused || b.Choosing || title || input.Pause ? 0 : 100;
        bool step = Clock.Advance() > 0;
        if (b.Paused || b.Choosing)
        {
            int count = b.Paused ? 4 : 3;
            b.Cursor = (b.Cursor + count + Math.Sign(input.Navigate)) % count;
            if (input.Confirm) Select();
            return;
        }
        if (input.Pause) return;
        if (title)
        {
            if (input.Confirm || input.Attack) RequestScene(Room.Exit);
            return;
        }
        // Freeze suspends the clock, not the tape. Keep one buffered press.
        b.PendingRoll |= input.Roll;
        b.PendingAttack |= input.Attack;
        if (!step) return;
        MoveHero(input);
        foreach (var foe in Foes)
            if (foe.Unit.Hp > 0) Think(foe);
        Shots();
        // A committed strike resolves on a trade, even if it was fatal.
        if (b.PendingAttack && !Active(b.Blade) && !Active(b.Roll)) Attack();
        b.PendingAttack = b.PendingRoll = false;
        if (Run.Hp <= 0)
        {
            Run.Won = false;
            RequestScene("result");
            return;
        }
        for (int i = b.Drops.Count - 1; i >= 0; i--)
        {
            if (Run.Hp == Run.Max || Vector2.DistanceSquared(b.Drops[i], Hero.Center) > 30 * 30) continue;
            Run.Hp = Math.Min(Run.Max, Run.Hp + Rules.Heal);
            Burst(b.Drops[i], "heal");
            b.Drops.RemoveAt(i);
            b.Sounds |= Pickup;
        }
        if (!b.Open && !Foes.Any(f => f.Unit.Hp > 0))
        {
            if (Room.Number < 4 && b.TideAt == 0)
            {
                b.TideAt = Now;
                b.Bolts.Clear();
                b.Sounds |= Roar;
                foreach (var f in Foes)
                {
                    Space.Teleport(f.Id, f.Spec.Echo);
                    f.Unit.Hp = f.Spec.Health;
                    f.Unit.Mode = Modes.Start(Now);
                    f.Unit.Walk = default;
                    f.Unit.Stranded = 0;
                    f.Body.Velocity = default;
                    Burst(f.Body.Center, "foam");
                }
                return;
            }
            b.Open = true;
            b.OpenAt = Now;
            b.Bolts.Clear();
            b.Sounds |= Door;
            if (Room.Number != 4) Offer();
        }
        if (!b.Open) return;
        if (Room.Number == 4)
        {
            if (Now - b.OpenAt >= 30)
            {
                Run.Won = true;
                RequestScene(Room.Exit);
            }
        }
        else if (Now > b.OpenAt && Vector2.DistanceSquared(Hero.Center, Gate) <= 38 * 38)
        {
            b.Cursor = 0;
            b.Choosing = true;
        }
    }

    void Offer()
    {
        var stream = World.GetResource<RandomStreams>().GetStream("relics");
        Span<int> bag = stackalloc int[] { 0, 1, 2, 3, 4, 5 };
        for (int i = 0; i < 3; i++)
        {
            int j = stream.NextInt(i, 6);
            (bag[i], bag[j]) = (bag[j], bag[i]);
            State.Choice[i] = bag[i];
        }
    }

    void Select()
    {
        var b = State;
        if (b.Paused)
        {
            switch (b.Cursor)
            {
                case 0: b.Paused = false; break;
                case 1:
                    World.SetResource(new Voyage
                    {
                        Hp = Rules.Health, Max = Rules.Health, Volume = Run.Volume, Language = Run.Language
                    });
                    RequestScene("quay");
                    break;
                case 2: Run.Volume = (Run.Volume + 1) % 5; break;
                case 3: Run.Language ^= 1; break;
            }
            return;
        }
        int choice = b.Choice[b.Cursor];
        Run.Relics[choice]++;
        if (choice == 3)
        {
            Run.Max += Rules.Shell;
            Run.Hp += Rules.Shell;
        }
        RequestScene(Room.Exit);
    }

    void MoveHero(Input input)
    {
        var b = State;
        var direction = new Vector2(Math.Sign(input.X), Math.Sign(input.Y));
        if (direction != default)
        {
            direction = Unit(direction);
            b.Facing = direction;
        }
        if (b.PendingRoll && !Active(b.Breath))
        {
            b.Slide = b.Facing;
            b.Roll.Start(Now, RollTicks);
            b.Breath.Start(Now, RollTicks + 16);
            b.Sounds |= Dodge;
            Burst(Hero.Center, "foam");
        }
        Hero.Velocity = Active(b.Roll) ? b.Slide * 380 : direction * Rules.Speed;
        Space.Move("hero", DeltaSeconds);
    }

    void Attack()
    {
        var b = State;
        b.Blade.Start(Now, Interval);
        b.Ripple = new(0, 1, Now, 7);
        b.Sounds |= Swing;
        foreach (var f in Foes)
        {
            var at = f.Body.Center;
            if (b.TideAt != 0 && Now - b.TideAt < 36) break;
            if (f.Unit.Hp <= 0 || Vector2.DistanceSquared(Hero.Center, at) > Reach * Reach ||
                !Clear(Hero.Center, at)) continue;
            int power = Rules.Power + Run.Relics[0] * Rules.Edge;
            if (b.Roll.Started && Now - b.Roll.StartTick < RollTicks + 10) power += Run.Relics[5] * Rules.Spark;
            f.Unit.Hp = Math.Max(0, f.Unit.Hp - power);
            f.Unit.FlashUntil = Now + 4;
            b.Sounds |= Impact;
            Burst(at, "hit");
            Clock.Freeze(2);
            b.Shaken = Now + 3;
            if (f.Unit.Hp != 0) continue;
            Run.Defeated++;
            if (World.GetResource<RandomStreams>().GetStream("loot").NextInt(0, 100) < Rules.Drop)
                b.Drops.Add(at);
        }
    }

    void Burst(Vector2 center, string name) =>
        State.Sparks.TryAddBurst(new(name, Now, center, 0, (uint)(Tick * 31 + State.Sparks.Count)), retainTicks: 16);

    void Damage(int amount)
    {
        var b = State;
        if (Active(b.Roll) || Active(b.Grace) || Run.Hp <= 0) return;
        int loss = Math.Min(amount, Run.Hp);
        Run.Hp -= loss;
        Run.Damage[Room.Number - 1] += loss;
        b.Grace.Start(Now, Rules.Grace);
        b.HitAt = Now;
        b.Sounds |= Hurt;
        b.Shaken = Now + 6;
        Clock.Freeze(3);
        Burst(Hero.Center, "hit");
    }

    void Shots()
    {
        var shots = State.Bolts;
        for (int i = shots.Count - 1; i >= 0; i--)
        {
            var shot = shots[i];
            var delta = shot.Speed * DeltaSeconds;
            var dest = shot.Point + delta;
            if (Now >= shot.End || Space.CastCircle(shot.Point, 5, delta, "wall") != null)
            {
                shots.RemoveAt(i);
                continue;
            }
            if (Vector2.DistanceSquared(dest, Hero.Center) <= 18 * 18)
            {
                Damage(shot.Damage);
                shots.RemoveAt(i);
            }
            else shots[i] = shot with { Point = dest };
        }
    }

    void Think(Opponent f)
    {
        if (State.TideAt != 0 && Now - State.TideAt < 36) return;
        var u = f.Unit;
        var spec = f.Spec;
        var body = f.Body;
        var offset = Hero.Center - body.Center;
        float distance = offset.Length();
        bool boss = spec.Kind == "bell";
        bool sees = Clear(body.Center, Hero.Center);
        if (boss && !u.Enraged && u.Hp * 2 <= spec.Health)
        {
            u.Enraged = true;
            u.Pattern = 0;
            State.Sounds |= Roar;
            State.Shaken = Now + 8;
            Burst(body.Center, "hit");
        }
        switch (u.Mode.Current)
        {
            case "tell":
                if (Active(u.Timer)) return;
                if (u.Strike == "ram")
                {
                    Modes.Step(ref u.Mode, Now, "charge");
                    u.Timer.Start(Now, boss ? 19 : 15);
                    return;
                }
                if (u.Strike == "claw")
                {
                    if (distance <= 59 && sees) Damage(spec.Power);
                }
                else if (sees)
                {
                    var n = u.Aim;
                    Shoot(n);
                    if (boss)
                    {
                        Shoot(new(-n.Y, n.X)); Shoot(new(n.Y, -n.X)); Shoot(-n);
                        if (u.Enraged)
                        {
                            var diagonal = Unit(new(n.X - n.Y, n.X + n.Y));
                            Shoot(diagonal); Shoot(-diagonal);
                            Shoot(new(-diagonal.Y, diagonal.X)); Shoot(new(diagonal.Y, -diagonal.X));
                        }
                    }
                    State.Sounds |= Shot;
                }
                Rest();
                return;
            case "rush":
                body.Velocity = u.Aim * (boss ? 340 : 310);
                var result = Space.Move(f.Id, DeltaSeconds);
                if (Vector2.DistanceSquared(body.Center, Hero.Center) <= (boss ? 44 * 44 : 30 * 30) &&
                    Clear(body.Center, Hero.Center)) Damage(spec.Power);
                if (result.Blocked != Contact2D.None || !Active(u.Timer)) Rest();
                return;
            case "rest":
                if (!Active(u.Timer)) Modes.Step(ref u.Mode, Now, "ready");
                return;
        }
        string kind = boss ? (u.Pattern % (u.Enraged ? 2 : 3) == 0 ? "eye" : "ram") : spec.Kind;
        float range = kind == "claw" ? 46 : kind == "ram" ? 230 : 390;
        if (sees && distance <= range)
        {
            u.Strike = kind;
            u.Aim = Unit(offset);
            u.Pattern++;
            u.Timer.Start(Now, u.Enraged ? spec.Tell * 2 / 3 : spec.Tell);
            Modes.Step(ref u.Mode, Now, "warn");
            body.Velocity = default;
            u.Walk = default;
            return;
        }
        if (sees && Space.CastCircle(body.Center, body.Radius!.Value, offset, "wall") == null)
        {
            body.Velocity = Unit(offset) * spec.Speed;
            u.Walk = default;
        }
        else
        {
            // Walk all the way to the last reachable cell. If cut off,
            // patrol a nearby clear cell, then try the target again.
            if (u.Walk.Status == WalkStatus2D.Idle || Now >= u.SearchAt)
            {
                var goal = Hero.Center;
                if (u.Stranded > 0 && Now - u.Stranded < 30) goal = u.Walk.Goal;
                else u.Stranded = 0;
                Paths.Find(Space, f.Id, goal, ref u.Walk);
                u.SearchAt = Now + 24;
            }
            if (Space.Follow(f.Id, ref u.Walk, spec.Speed, DeltaSeconds) == WalkStatus2D.Blocked)
            {
                u.Stranded = Now;
                foreach (var dir in Patrol)
                {
                    var next = body.Center + dir * Cell;
                    if (Space.CastCircle(body.Center, body.Radius!.Value, next - body.Center, "wall") != null) continue;
                    Paths.Find(Space, f.Id, next, ref u.Walk);
                    Space.Follow(f.Id, ref u.Walk, spec.Speed, DeltaSeconds);
                    u.SearchAt = Now + 30;
                    break;
                }
            }
        }
        Space.Move(f.Id, DeltaSeconds);

        void Rest()
        {
            Modes.Step(ref u.Mode, Now, "wait");
            u.Timer.Start(Now, u.Enraged ? spec.Recovery / 2 : spec.Recovery);
            body.Velocity = default;
        }

        void Shoot(Vector2 dir) => State.Bolts.Add(new(body.Center, dir * Rules.BoltSpeed, spec.Power, Now + 120));
    }

    static readonly Vector2[] Patrol = [Vector2.UnitX, Vector2.UnitY, -Vector2.UnitX, -Vector2.UnitY];
}
