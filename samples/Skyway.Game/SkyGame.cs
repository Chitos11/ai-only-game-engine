using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.ThreeD;

namespace Skyway;

public sealed record Course(Spot[] Cores, Barrier[] Walls);
[method: JsonConstructor]
public readonly record struct Spot(float X, float Z);
[method: JsonConstructor]
public readonly record struct Barrier(float X, float Z, float Width);
public enum Flight { Running, Won, Fell }

public readonly record struct Drive
{
    public int X { get; }
    public int Z { get; }

    [JsonConstructor]
    public Drive(int x, int z)
    {
        if (x is < -1 or > 1 || z is < -1 or > 1)
            throw new InvalidDataException("x and z must be -1, 0 or 1.");
        (X, Z) = (x, z);
    }
}

public sealed class PowerCore(Vector3 position)
{
    [JsonConstructor]
    public PowerCore(Vector3 position, bool taken) : this(position) => Taken = taken;

    public Vector3 Position { get; } = position;
    public bool Taken { get; internal set; }
}

public sealed class SkyProgress
{
    public int Collected { get; set; }
    public Flight Status { get; set; }
}

public sealed class SkyGame : SystemSimulation<Drive>
{
    public static readonly Box3D Deck = new(new(0, -.5f, -14), new(10, 1, 36));
    public static readonly Vector3 Gate = new(0, .5f, -29);

    private Box3D[] _solids;
    private SkyProgress Progress => World.GetResource<SkyProgress>();
    public Course Course { get; }
    public BoxBody3D Player { get; private set; } = new(new(0, .5f, 0), new(.8f, 1, .8f));
    public int Collected => Progress.Collected;
    public int Total => World.Read<PowerCore>().Length;
    public Flight Status => Progress.Status;
    public override bool Finished => Status != Flight.Running;

    public Camera3D Camera
    {
        get
        {
            var focus = new Vector3(Player.Center.X * .65f, 0, Player.Center.Z);
            return new(focus + new Vector3(0, 5.2f, 7.2f), focus + new Vector3(0, .55f, -4.8f), Vector3.UnitY, .92f);
        }
    }

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<BoxBody3D>("engine.boxbody3d");
        registry.Register<Box3D>("engine.box3d");
        registry.Register<Vector3>("engine.vector3");
        registry.Register<PowerCore>("skyway.powercore");
        registry.RegisterResource<SkyProgress>("skyway.progress");
    }

    public SkyGame(Course course) : base(60)
    {
        if (course.Cores.Length is < 1 or > 32 || course.Cores.Distinct().Count() != course.Cores.Length)
            throw new InvalidDataException("Provide 1 to 32 distinct cores.");
        if (course.Walls.Length > 32) throw new InvalidDataException("Too many walls.");
        Course = course;
        RegisterComponents(Components);
        World.AddResource(new SkyProgress());
        World.Spawn("pilot").Add(Player);
        World.Spawn("gate").Add(Gate);
        int index = 0;
        foreach (var wall in course.Walls)
        {
            if (!(wall.Width >= .5f && wall.Width <= 9 && Math.Abs(wall.X) + wall.Width / 2 <= 5 &&
                  wall.Z is >= -27 and <= -2))
                throw new InvalidDataException("Place walls on the deck between z = -27 and -2.");
            var box = new Box3D(new(wall.X, .625f, wall.Z), new(wall.Width, 1.25f, 1));
            if (World.Components<Box3D>().Any(box.Overlaps)) throw new InvalidDataException("Walls overlap.");
            World.Spawn($"wall-{++index}").Add(box);
        }
        _solids = BuildSolids();
        index = 0;
        foreach (var core in course.Cores)
        {
            var position = new Vector3(core.X, .8f, core.Z);
            if (!(Math.Abs(core.X) <= 4.5f && core.Z is >= -28 and <= -1) ||
                World.Components<Box3D>().Any(w => w.TouchesSphere(position, .5f)))
                throw new InvalidDataException("Place cores on the deck and clear of walls.");
            World.Spawn($"core-{++index}").Add(new PowerCore(position));
        }
        AddSystem(Move);
        AddSystem(_ => CheckTriggers());
    }

    private Box3D[] BuildSolids() => [Deck, .. World.Components<Box3D>()];

    protected override void OnRestored()
    {
        _ = Progress;
        Player = World.Find("pilot").Get<BoxBody3D>();
        _solids = BuildSolids();
    }

    private void Move(Drive input)
    {
        var direction = new Vector3(input.X, 0, input.Z);
        if (direction != Vector3.Zero) direction = Vector3.Normalize(direction);
        Player.Velocity = direction * 6 + Vector3.UnitY * (Player.Velocity.Y - 20 * DeltaSeconds);
        Player.Move(_solids, DeltaSeconds);
    }

    private void CheckTriggers()
    {
        var progress = Progress;
        foreach (var core in World.Read<PowerCore>())
        {
            if (core.Taken || !Player.Bounds.TouchesSphere(core.Position, .5f)) continue;
            core.Taken = true;
            progress.Collected++;
        }
        if (Player.Center.Y < -2.5f) progress.Status = Flight.Fell;
        else if (progress.Collected == Total && Player.Bounds.TouchesSphere(Gate, .6f)) progress.Status = Flight.Won;
    }

    public object Snapshot(string? id)
    {
        IEnumerable<Entity> selection = id == null ? World.Entities : [World.Find(id)];
        var eye = Camera.Position;
        return new
        {
            Status, Collected, Total, camera = new { eye.X, eye.Y, eye.Z },
            entities = selection.Select(e =>
            {
                var core = e.Has<PowerCore>() ? e.Get<PowerCore>() : null;
                var p = core != null ? core.Position : e.Has<Box3D>() ? e.Get<Box3D>().Center :
                    e.Has<BoxBody3D>() ? Player.Center : Gate;
                return new { e.Id, p.X, p.Y, p.Z, taken = core?.Taken };
            })
        };
    }
}
