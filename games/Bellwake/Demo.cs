using Engine.Core;
using Engine.Rendering;
using Engine.TwoD;
using System.Numerics;

namespace Starter;

internal readonly record struct PlayerOptions(int Volume, int Language);
internal readonly record struct Input(int X = 0, int Y = 0, bool Attack = false, bool Roll = false,
    bool Confirm = false, bool Pause = false, int Navigate = 0, PlayerOptions? StartOptions = null);

internal sealed record Room([property: ComponentRange(0, 5)] int Number,
    [property: SceneReference] string Exit, string[] Rows);

internal sealed record Tuning(
    [property: ComponentRange(1, 99)] int Health,
    [property: ComponentRange(1, 40)] int Power,
    [property: ComponentRange(30, 300)] int Speed,
    [property: ComponentRange(32, 160)] int Reach,
    [property: ComponentRange(6, 60)] int Interval,
    [property: ComponentRange(2, 20)] int Roll,
    [property: ComponentRange(1, 120)] int Grace,
    [property: ComponentRange(0, 100)] int Drop,
    [property: ComponentRange(1, 50)] int Heal,
    [property: ComponentRange(40, 480)] int BoltSpeed,
    [property: ComponentRange(1, 10)] int Edge,
    [property: ComponentRange(1, 80)] int Wave,
    [property: ComponentRange(1, 10)] int Tempo,
    [property: ComponentRange(1, 12)] int Shell,
    [property: ComponentRange(1, 12)] int Tide,
    [property: ComponentRange(1, 12)] int Spark);

internal sealed record Foe(string Kind, Vector2 Echo, [property: ComponentRange(1, 600)] int Health,
    [property: ComponentRange(1, 10)] int Power, [property: ComponentRange(10, 270)] int Speed,
    [property: ComponentRange(5, 90)] int Tell, [property: ComponentRange(5, 120)] int Recovery);

internal sealed class Brain
{
    public int Hp;
    public StateValue Mode;
    public TickTimer Timer;
    public Vector2 Aim;
    public PathWalk2D Walk;
    public long SearchAt, FlashUntil, Stranded;
    public bool Enraged;
    public int Pattern;
    public string Strike = "";
}

internal readonly record struct Opponent(string Id, CollisionBody2D Body, Foe Spec, Brain Unit);
internal sealed record Bolt(Vector2 Point, Vector2 Speed, int Damage, long End);

internal sealed class Voyage
{
    public int Hp, Max, Defeated;
    public int[] Relics = new int[6];
    public int[] Damage = new int[4];
    public int Volume = 3;
    public bool Won;
    public int Language;
}

internal sealed class Battle
{
    public GameClock Clock = new();
    public TickTimer Blade, Roll, Grace, Breath;
    public Vector2 Facing = -Vector2.UnitY, Slide;
    public bool Open, Choosing, Paused, PendingRoll, PendingAttack;
    public int Cursor, Sounds;
    public long TideAt, Shaken, HitAt = -100, OpenAt;
    public int[] Choice = new int[3];
    public List<Bolt> Bolts = [];
    public List<Vector2> Drops = [];
    public ParticleList Sparks = new(48);
    public Tween<float> Ripple;
}

internal sealed partial class Demo : Simulation<Input>
{
    public const int Cell = 40, Columns = 20, Rows = 12;
    public static readonly Vector2 Gate = new(420, 60);
    public Room Room => World.GetResource<Room>();
    public Tuning Rules => World.GetResource<Tuning>();
    public Battle State => World.GetResource<Battle>();
    public Voyage Run => World.GetResource<Voyage>();
    public GameClock Clock => State.Clock;
    public long Now => Clock.Tick;
    public CollisionSpace2D Space => CollisionSpace2D.For(World);
    public CollisionBody2D Hero => World.Find("hero").Get<CollisionBody2D>();
    public Opponent[] Foes { get; private set; } = [];
    public Pathfinder2D Paths { get; private set; } = null!;
    public override bool Finished => Room.Number == 5;
    public int Reach => Rules.Reach + Rules.Wave * Run.Relics[1];
    public int Interval => Math.Max(5, Rules.Interval - Rules.Tempo * Run.Relics[2]);
    public int RollTicks => Rules.Roll + Rules.Tide * Run.Relics[4];
    protected override IEnumerable<string> CarryResources => ["bell.voyage"];
    readonly string source;
    readonly long seed;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        RandomStreams.Register(registry);
        CollisionSpace2D.Register(registry);
        registry.Register<Foe>("bell.foe");
        registry.Register<Brain>("bell.brain", runtimeOnly: true);
        registry.RegisterResource<Room>("bell.room");
        registry.RegisterResource<Tuning>("bell.rules");
        registry.RegisterResource<Voyage>("bell.voyage", runtimeOnly: true);
        registry.RegisterResource<Battle>("bell.battle", runtimeOnly: true);
    }

    // The candidate world is read-only until the scene passes validation.
    // The collision space gets its tiles later, in Bind.
    static bool Fits(Room room, Vector2 center, float radius)
    {
        if (center.X < radius || center.X > Columns * Cell - radius ||
            center.Y < radius || center.Y > Rows * Cell - radius) return false;
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Columns; x++)
        {
            if (room.Rows[y][x] != '#') continue;
            var corner = new Vector2(x * Cell, y * Cell);
            var nearest = Vector2.Clamp(center, corner, corner + new Vector2(Cell));
            // A circle tangent to a wall or corner is a valid spawn.
            if (Vector2.DistanceSquared(center, nearest) < radius * radius) return false;
        }
        return true;
    }

    public Demo(string scene, long seed = 0) : base(30)
    {
        source = scene;
        this.seed = seed;
        RegisterComponents(Components);
        LoadScene(scene, (world, errors) =>
        {
            if (errors.HasInputErrors) return;
            if (!world.HasResource<Tuning>()) errors.ResourceError("bell.rules", "Supply combat settings.");
            if (!world.HasResource<Room>()) { errors.ResourceError("bell.room", "Supply a chart."); return; }
            var room = world.GetResource<Room>();
            if (room.Rows == null || room.Rows.Length != Rows ||
                room.Rows.Any(s => s == null || s.Length != Columns || s.Any(c => c != '.' && c != '#')))
            {
                errors.ResourceError("bell.room", "rows must contain 12 lines of 20 dots or walls (#).");
                return;
            }
            if (room.Rows[0].Contains('.') || room.Rows[^1].Contains('.') ||
                room.Rows.Any(r => r[0] != '#' || r[^1] != '#') || room.Rows[1][10] != '.')
                errors.ResourceError("bell.room", "Close the border and keep the north gate free.");
            if (!world.Entities.Any(e => e.Id == "hero" && e.Has<CollisionBody2D>()))
                errors.EntitiesError("Supply hero with engine.collision.");
            if (room.Number is > 0 and < 5 && !world.Entities.Any(e => e.Has<Foe>()))
                errors.EntitiesError("A battle needs at least one enemy.");
            foreach (var e in world.Entities)
            {
                if (e.Has<Foe>() && (e.Get<Foe>().Kind is not ("claw" or "eye" or "ram" or "bell") ||
                    !e.Has<CollisionBody2D>()))
                    errors.EntityError(e.Id, "bell.foe", "Use claw, eye, ram or bell with a collision body.");
                if (!e.Has<CollisionBody2D>()) continue;
                var body = e.Get<CollisionBody2D>();
                if (body.Radius is not float radius)
                {
                    errors.EntityError(e.Id, "engine.collision", "Bellwake requires a circle. Use radius instead of size.", "size");
                    continue;
                }
                if (!Fits(room, body.Center, radius))
                    errors.EntityError(e.Id, "engine.collision", "The starting circle must clear all walls.", "center");
                if (e.Has<Foe>() && !Fits(room, e.Get<Foe>().Echo, radius))
                    errors.EntityError(e.Id, "bell.foe", "The second wave circle must clear all walls.", "echo");
            }
        });
        World.AddResource(new RandomStreams(seed));
        World.AddResource(new Voyage { Hp = Rules.Health, Max = Rules.Health });
        World.AddResource(new Battle());
        foreach (var e in World.Entities)
            if (e.Has<Foe>()) e.Add(new Brain { Hp = e.Get<Foe>().Health, Mode = Modes.Start(0) });
        Bind();
    }

    void Bind()
    {
        var map = new TileMap2D(Room.Rows, Cell);
        Space.RegisterTiles("wall", map.Solids);
        Paths = new(map);
        Foes = World.Entities.Where(e => e.Has<Foe>()).Select(e =>
            new Opponent(e.Id, e.Get<CollisionBody2D>(), e.Get<Foe>(), e.Get<Brain>())).ToArray();
    }

    protected override void OnRestored() => Bind();
    public Demo Restart() => RestartScenes() ? this : new(source, seed);

    public object Snapshot(string? id)
    {
        if (id != null) World.Find(id);
        var b = State;
        return new { room = Room.Number, time = Now, Run.Hp, Run.Max, Run.Won, Run.Relics, Run.Damage,
            Run.Defeated, Run.Volume, Run.Language, wave = b.TideAt == 0 ? 1 : 2, b.Open, b.Paused, b.Choosing, b.Cursor, b.Choice,
            x = Hero.Center.X, y = Hero.Center.Y, rolling = Active(b.Roll), shield = Active(b.Grace),
            enemies = Foes.Count(f => f.Unit.Hp > 0), phase = Foes.Any(f => f.Unit.Enraged) ? 2 : 1,
            telling = Foes.Any(f => f.Unit.Hp > 0 && f.Unit.Mode.Current == "tell"),
            shots = b.Bolts.Count, drops = b.Drops.Count, b.Sounds };
    }
}
