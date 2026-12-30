using Engine.Core;
using Engine.ThreeD;
using System.Numerics;

namespace Driftloom;

public readonly record struct Intent(int X = 0, int Z = 0, bool Jump = false, int Turn = 0, int Look = 0,
    int Zoom = 0, bool Cycle = false, bool Use = false, string? Pick = null, bool Accept = false,
    bool Pause = false, int Menu = 0, int Adjust = 0, bool Pad = false, Passport? Load = null, bool Back = false, bool? Warning = null, bool Map = false);

public sealed record Passport(int Stage, int Extra, int Falls, int Caught, int Volume, int Speed, bool Invert, bool Korean);

public sealed class Island
{
    [ComponentRange(0, 4)] public required int Stage { get; init; }
    [SceneReference] public required string Next { get; init; }
    [ComponentRange(1, 9)] public float Speed { get; init; } = 4.8f;
    [ComponentRange(3, 14)] public float Jump { get; init; } = 8;
    [ComponentRange(10, 40)] public float Gravity { get; init; } = 20;
    public int Sky { get; init; }
    public int Mist { get; init; }
    [ComponentRange(0, 1)] public float Fog { get; init; }
    [ComponentRange(20, 200)] public int Length { get; init; }
}

public sealed class Part
{
    public required string Kind { get; init; }
    public Vector3 From { get; init; }
    public Vector3 To { get; init; }
    public string? Rider { get; init; }
    public int Travel { get; init; }
    public int Dwell { get; init; }
    public int Phase { get; set; }
    public bool Active { get; set; }
    public bool Reverse { get; set; }
    public int Alert { get; set; }
    public Vector3 Aim { get; set; }
}

public sealed class Trip
{
    public int Extra { get; set; }
    public int Falls { get; set; }
    public int Caught { get; set; }
    public int Volume { get; set; } = 4;
    public int Speed { get; set; } = 2;
    public bool Invert { get; set; }
    public bool Korean { get; set; }
    public bool Pad { get; set; }
    public bool Warning { get; set; }
    public int Continue { get; set; } = 1;
}

public sealed class Run
{
    public int Required { get; set; }
    public int Extra { get; set; }
    public int Yaw { get; set; }
    public float Tilt { get; set; } = 2;
    public float Distance { get; set; } = 7;
    public float Arm { get; set; } = 9;
    public string? Selected { get; set; }
    public bool Grounded { get; set; } = true;
    public bool Held { get; set; }
    public int Grace { get; set; } = 3;
    public string? Support { get; set; }
    public Vector3 Safe { get; set; }
    public bool Map { get; set; }
    public bool Paused { get; set; }
    public int Menu { get; set; }
    public int Steps { get; set; }
    public int Facing { get; set; }
    public int Pulse { get; set; }
    public int Sounds { get; set; }
    public Vector3 Spark { get; set; }
    public TickTimer Shield;
    public TickTimer Burst;
    public TickTimer Dust;
}

public sealed record Piece(string Id, Part Info, CollisionBody3D Body)
{
    public string Kind => Info.Kind;
    public Vector3 P => Body.Center;
    public Vector3 Size => Body.Size ?? new Vector3(2 * Body.Radius!.Value);
    public float Top => P.Y + Size.Y / 2;
}

public sealed partial class Loom : Simulation<Intent>
{
    public static readonly string[] Rooms = ["title", "dawn", "port", "dusk", "end"];
    public Trip T => World.GetResource<Trip>();
    public Run S => World.GetResource<Run>();
    public Island Level => World.GetResource<Island>();
    public GameClock Clock => World.GetResource<GameClock>();
    public long Now => Clock.Tick;
    public CollisionSpace3D Space => CollisionSpace3D.For(World);
    public CollisionBody3D Hero => World.Find("hero").Get<CollisionBody3D>();
    public Vector3 P => Hero.Center;
    public bool Playing => Level.Stage is >= 1 and <= 3;
    public override bool Finished => Level.Stage == 4;
    protected override IEnumerable<string> CarryResources => ["loom.trip"];

    // This cache only holds views of registered data. Discard on every world change.
    private World? cached;
    private long revision;
    private Piece[] pieces = [];
    public Piece[] Pieces
    {
        get
        {
            if (cached == World && revision == World.StructureVersion) return pieces;
            revision = World.StructureVersion;
            cached = World;
            pieces = World.Entities.Select(e => new Piece(e.Id, e.Get<Part>(), e.Get<CollisionBody3D>())).ToArray();
            return pieces;
        }
    }

    public Piece Get(string id)
    {
        foreach (var p in Pieces) if (p.Id == id) return p;
        throw new KeyNotFoundException(id);
    }

    public static void Register(ComponentRegistry registry)
    {
        CollisionSpace3D.Register(registry);
        registry.Register<Part>("loom.part");
        registry.RegisterResource<Island>("loom.island");
        registry.RegisterResource<GameClock>("loom.clock");
        registry.RegisterResource<Run>("loom.run", runtimeOnly: true);
        registry.RegisterResource<Trip>("loom.trip", runtimeOnly: true);
    }

    public Loom(string json) : base(30)
    {
        Register(Components);
        LoadScene(json, ValidateIsland);
        World.AddResource(new Trip());
        World.AddResource(new Run { Safe = P });
    }

    static void ValidateIsland(World world, SceneValidation errors)
    {
        if (errors.HasInputErrors) return;
        if (!world.HasResource<Island>() || !world.HasResource<GameClock>())
            errors.EntitiesError("Supply loom.island and loom.clock.");
        bool hero = false;
        foreach (var e in world.Entities)
        {
            if (!e.Has<Part>() || !e.Has<CollisionBody3D>())
            {
                errors.EntityError(e.Id, null, "Each object needs a part and a body.");
                continue;
            }
            if (e.Id == "hero" && e.Get<Part>().Kind == "hero") hero = true;
        }
        if (!hero) errors.EntitiesError("Missing hero.");
        if (errors.HasInputErrors || !hero || !world.HasResource<Island>()) return;
        var objects = world.Entities.Where(e => e.Has<Part>() && e.Has<CollisionBody3D>())
            .Select(e => new Piece(e.Id, e.Get<Part>(), e.Get<CollisionBody3D>())).ToDictionary(p => p.Id);
        var level = world.GetResource<Island>();
        foreach (var item in objects.Values)
        {
            var part = item.Info;
            void Error(string field, string message) => errors.EntityError(item.Id, "loom.part", message, field);
            if (item.Body.Size == null)
                errors.EntityError(item.Id, "engine.collision3d", "Use a box here.", "size");
            if (part.Kind is "rail" or "boat" or "guard")
            {
                if (part.From != item.P) Error("from", "Route must begin at the body's center.");
                if (part.To == part.From || Math.Abs(part.To.Z) > level.Length + 5 ||
                    Math.Abs(part.To.X) > 20 || Math.Abs(part.To.Y) > 10)
                    Error("to", "Route needs a distinct destination on the island.");
                if (part.Travel is < 1 or > 1800 || Vector3.Distance(part.To, part.From) > part.Travel * .25f)
                    Error("travel", "Choose 1..1800 ticks, at most 0.25 units per tick.");
                if (part.Dwell is < 0 or > 600) Error("dwell", "Use 0..600 ticks.");
            }
            if (part.Kind == "spike" && part.Travel is < 30 or > 600)
                Error("travel", "Use 30..600 ticks for a spike cycle.");
            if (part.Rider != null || part.Kind == "boat")
            {
                if (part.Rider == null || !objects.TryGetValue(part.Rider, out var box) || box.Kind != "crate" ||
                    Math.Abs(box.P.Y - box.Size.Y / 2 - item.Top) > .001f ||
                    Math.Abs(box.P.X - item.P.X) > (item.Size.X - box.Size.X) / 2 ||
                    Math.Abs(box.P.Z - item.P.Z) > (item.Size.Z - box.Size.Z) / 2)
                    Error("rider", "Name a crate standing on this platform.");
            }
            if (item.Body.Layer is not ("hero" or "guard" or "solid")) continue;
            foreach (var wall in objects.Values)
            {
                if (wall.Id == item.Id || wall.Body.Layer != "solid") continue;
                var overlap = (item.Size + wall.Size) / 2 - Vector3.Abs(item.P - wall.P);
                if (overlap.X > .0001f && overlap.Y > .0001f && overlap.Z > .0001f)
                    errors.EntityError(item.Id, "engine.collision3d", "Starts inside " + wall.Id, "center");
            }
        }
    }

    public object Inspect() => new
    {
        stage = Level.Stage, required = Finished ? 6 : S.Required, extra = T.Extra + S.Extra,
        T.Falls, T.Caught, T.Warning, T.Pad, T.Continue, T.Korean, T.Invert, T.Speed, T.Volume, S.Paused, S.Menu, S.Map,
        S.Yaw, S.Tilt, S.Distance, S.Selected, S.Support, S.Grounded, S.Sounds,
        x = P.X, y = P.Y, z = P.Z, camera = new { Camera().Position.X, Camera().Position.Y, Camera().Position.Z }, now = Now
    };
}
