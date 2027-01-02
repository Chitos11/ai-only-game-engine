using Engine.Core;

namespace Wickwharf;

public readonly record struct Drive(int X = 0, int Z = 0, bool Act = false);

public sealed record Tide(int Seconds, int Pace, int HitCost, int CrabPace, int Patrol, float Shadow);
public sealed record Boots([property: AssetReference("model")] string Foot, [property: AssetReference("model")] string Wing);
public sealed record Pincers([property: AssetReference("model")] string Arm);
public sealed record Boards([property: AssetReference("model")] string Sun, [property: AssetReference("model")] string Sand,
                            [property: AssetReference("model")] string Oak);

// X, Z, W and D are integral centimetres. Y and Height only affect the artwork.
public sealed record Place([property: AssetReference("model")] string Model, string Role = "prop",
    int X = 0, int Z = 0, int W = 100, int D = 100, float Y = 0, float Height = 1, bool Mirror = false, float Footprint = 1)
{
    public bool Blocks(int x, int z) =>
        2 * Math.Abs(x-X) < W + 2 * Shift.Radius && 2 * Math.Abs(z-Z) < D + 2 * Shift.Radius;

    public bool Near(int x, int z) => (x-X)*(x-X) + (z-Z)*(z-Z) <= 87*87;
}

public enum Phase { Title, Working, Clear, Fog }

public sealed class Shift
{
    public const int Radius = 41;
    public Phase Status { get; set; }
    public int X { get; set; }
    public int Z { get; set; }
    public int Left { get; set; }
    public int Facing { get; set; }
    public bool Walking { get; set; }
    public int Carry { get; set; } = -1;
    public int Lower { get; set; }
    public int Lit { get; set; }
    public int Delivered { get; set; }
    public int Crab { get; set; }
    public int Direction { get; set; } = 1;
    public int Stun { get; set; }
    public int Grace { get; set; }
    public int Hits { get; set; }
}

public sealed class Harbour : Simulation<Drive>
{
    public const int Hz = 20;
    readonly string source;
    public Harbour Restart() => new(source);
    public Shift State => World.GetResource<Shift>();
    public Tide Rules => World.GetResource<Tide>();
    public Place[] Walls { get; private set; } = [];
    public Place[] Lamps { get; private set; } = [];
    public Place Pad { get; private set; } = null!;
    public Place Enemy { get; private set; } = null!;
    public override bool Finished => State.Status is Phase.Clear or Phase.Fog;
    public static Harbour Load(string file) => new(File.ReadAllText(file));

    public static void Register(ComponentRegistry registry)
    {
        registry.Register<Place>("quay.place");
        registry.Register<Boots>("quay.parts");
        registry.Register<Pincers>("quay.claws");
        registry.Register<Boards>("quay.boards");
        registry.RegisterResource<Tide>("quay.tide");
        registry.RegisterResource<Shift>("quay.shift", runtimeOnly: true);
    }

    public Harbour(string source) : base(Hz)
    {
        this.source = source;
        Register(Components);
        LoadScene(source, Validate);
        OnRestored();
        var start = World.Components<Place>().Single(p => p.Role == "start");
        World.AddResource(new Shift { X = start.X, Z = start.Z, Left = Rules.Seconds * Hz, Crab = Enemy.X });
    }

    protected override void OnRestored()
    {
        var places = World.Components<Place>().ToArray();
        Walls = places.Where(p => p.Role == "wall").ToArray();
        Lamps = places.Where(p => p.Role == "lamp").ToArray();
        Pad = places.Single(p => p.Role == "pad");
        Enemy = places.Single(p => p.Role == "crab");
    }

    static void Validate(World world, SceneValidation errors)
    {
        if (errors.HasInputErrors) return;
        if (!world.HasResource<Tide>())
        {
            errors.ResourceError("quay.tide", "Set the shift duration, speeds and shadow distance.");
            return;
        }
        var tide = world.GetResource<Tide>();
        if (tide.Seconds is < 60 or > 180) errors.ResourceError("quay.tide", "seconds must be 60 to 180.", "seconds");
        if (tide.Pace is < 6 or > 12) errors.ResourceError("quay.tide", "pace must be 6 to 12.", "pace");
        if (tide.HitCost is < 1 or > 12 || tide.CrabPace is < 2 or > 10 || tide.Patrol is < 200 or > 840)
            errors.ResourceError("quay.tide", "Check hitCost (1..12), crabPace (2..10) and patrol (200..840).");
        if (tide.Shadow is < 0 or > 80) errors.ResourceError("quay.tide", "shadow must be 0 to 80.", "shadow");
        var all = world.Components<Place>().ToArray();
        foreach (string role in new[] { "start", "pad", "crab", "boards", "bases" })
            if (all.Count(p => p.Role == role) != 1) errors.EntitiesError($"Expected one {role}.");
        if (all.Count(p => p.Role == "lamp") != 4) errors.EntitiesError("Place four lanterns.");
        foreach (var e in world.Entities)
        {
            void Error(string message) => errors.EntityError(e.Id, "quay.place", message);
            if (!e.Has<Place>()) { Error("Missing place."); continue; }
            var p = e.Get<Place>();
            if (p.X is < -1800 or > 1800 || p.Z is < -1200 or > 1200 || p.W is < 1 or > 6000 ||
                p.D is < 1 or > 6000 || p.Height is < .05f or > 5f || p.Footprint is < .2f or > 3 || p.Y is < -2 or > 4)
            {
                Error("Position or scale out of range.");
                continue;
            }
            if (p.Role is "start" or "pad" or "lamp")
            {
                if (!Inside(p.X, p.Z) || all.Any(w => w.Role == "wall" && w.Blocks(p.X, p.Z)))
                    Error($"{p.Role} must be on the pier outside every wall.");
            }
            if (p.Role == "crab" && Math.Abs(p.X) > tide.Patrol) Error("Crab starts outside its patrol.");
            if (p.Role == "start" && !e.Has<Boots>() || p.Role == "crab" && !e.Has<Pincers>() ||
                p.Role == "boards" && !e.Has<Boards>()) Error("Missing model parts.");
            if (p.Role is not ("start" or "crab" or "lamp" or "wall" or "pad" or "prop" or "pairs" or "posts" or "boards" or "waves" or "bases"))
                Error("Unknown pier role.");
        }
    }

    static bool Inside(int x, int z) => Math.Abs(x) <= 886 && Math.Abs(z) <= 449;
    public bool Free(int x, int z)
    {
        if (!Inside(x,z)) return false;
        foreach (var wall in Walls) if (wall.Blocks(x,z)) return false;
        return true;
    }

    public int Nearby()
    {
        var s = State;
        for (int i = 0; i < Lamps.Length; i++)
            if ((s.Delivered & 1 << i) == 0 && Lamps[i].Near(s.X, s.Z)) return i;
        return -1;
    }

    protected override void Update(Drive input)
    {
        if (input.X is < -1 or > 1 || input.Z is < -1 or > 1) throw new InvalidDataException("Invalid direction.");
        var s = State;
        if (s.Status == Phase.Title)
        {
            if (input.Act) s.Status = Phase.Working;
            return;
        }
        if (Finished) return;
        var rule = Rules;
        s.Left--;
        s.Crab = Math.Clamp(s.Crab + s.Direction * rule.CrabPace, -rule.Patrol, rule.Patrol);
        if (Math.Abs(s.Crab) == rule.Patrol) s.Direction *= -1;
        if (s.Grace > 0) s.Grace--;
        s.Walking = false;
        if (s.Stun > 0) s.Stun--;
        else if (s.Lower > 0)
        {
            if (--s.Lower == 0)
            {
                s.Delivered |= 1 << s.Carry;
                s.Lit++;
                s.Carry = -1;
                if (s.Lit == Lamps.Length) s.Status = Phase.Clear;
            }
        }
        else
        {
            int speed = input.X * input.Z == 0 ? rule.Pace : (rule.Pace * 71 + 50) / 100;
            int x = s.X + input.X * speed, z = s.Z + input.Z * speed;
            // Test each axis independently to allow sliding along the fence.
            if (!Free(x, s.Z)) x = s.X;
            if (!Free(x, z)) z = s.Z;
            if (x != s.X || z != s.Z)
            {
                s.Walking = true;
                s.Facing = x != s.X ? Math.Sign(x-s.X) : 0;
                (s.X, s.Z) = (x, z);
            }
            if (s.Grace == 0 && Math.Abs(s.Crab-s.X) < 92 && Math.Abs(Enemy.Z-s.Z) < 76)
            {
                s.Hits++;
                s.Left -= rule.HitCost * Hz;
                s.Stun = 13;
                s.Grace = 58;
            }
            else if (input.Act)
            {
                if (s.Carry < 0) s.Carry = Nearby();
                else if (Pad.Near(s.X, s.Z)) s.Lower = 10;
            }
        }
        if (s.Left <= 0)
        {
            s.Left = 0;
            if (s.Status != Phase.Clear) s.Status = Phase.Fog;
        }
    }

    public object Snapshot(string? id)
    {
        var s = State;
        return new { s.Status, s.X, s.Z, s.Left, s.Carry, s.Lower, s.Hits, s.Stun, s.Lit, total = Lamps.Length,
            crab = s.Crab, selected = id == null ? null : World.Find(id).Get<Place>() };
    }
}
