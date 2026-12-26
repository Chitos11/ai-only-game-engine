using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.ThreeD;

namespace Skyway;

public sealed record ExitGate(Vector3 Position);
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

public sealed class PowerCore(Vector3 position, bool taken = false)
{
    public Vector3 Position { get; } = position;
    public bool Taken { get; internal set; } = taken;
}

public sealed class SkyProgress
{
    public int Collected { get; set; }
    public Flight Status { get; set; }
}

public sealed class SkyGame : SystemSimulation<Drive>
{
    public static readonly Box3D Deck = new(new(0, -.5f, -14), new(10, 1, 36));
    private const float CoreRadius = .5f, GateRadius = .6f;

    private readonly string _sceneJson;
    private Box3D[] _solids;
    private SkyProgress Progress => World.GetResource<SkyProgress>();
    public Vector3 Gate => World.Read<ExitGate>()[0].Position;
    public BoxBody3D Player { get; private set; }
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
        registry.Register<ExitGate>("skyway.gate");
        registry.Register<PowerCore>("skyway.powercore");
        registry.RegisterResource<SkyProgress>("skyway.progress", runtimeOnly: true);
    }

    public static SkyGame Load(string path) => new(File.ReadAllText(path));
    public SkyGame Restart() => RestartScenes() ? this : new(_sceneJson);

    public SkyGame(string sceneJson) : base(60)
    {
        RegisterComponents(Components);
        LoadScene(sceneJson, Validate);
        _sceneJson = sceneJson;
        World.AddResource(new SkyProgress());
        Player = World.Components<BoxBody3D>().Single();
        _solids = BuildSolids();
        AddSystem(Move);
        AddSystem(_ => CheckTriggers());
    }

    private static void Validate(World world, SceneValidation errors)
    {
        const string pilot = "engine.boxbody3d", gate = "skyway.gate", wall = "engine.box3d", core = "skyway.powercore";
        // A pilot or a trigger can precede the wall it touches in spawn order.
        var walls = world.Components<Box3D>().Take(32).ToArray();
        var locations = new HashSet<(float X, float Z)>();
        int pilots = 0, gates = 0, wallCount = 0, cores = 0;
        foreach (var entity in world.Entities)
        {
            string id = entity.Id;
            int roles = 0;
            if (entity.Has<BoxBody3D>())
            {
                roles++;
                if (++pilots > 1) errors.EntityError(id, pilot, "Expected exactly one pilot.");
                var body = entity.Get<BoxBody3D>().Bounds;
                if (body.Min.X < Deck.Min.X || body.Max.X > Deck.Max.X)
                    errors.EntityError(id, pilot, "Place the pilot within the deck width.", "center.x");
                if (body.Min.Y != 0)
                    errors.EntityError(id, pilot, "Place the pilot on the deck at half the body height.", "center.y");
                if (body.Min.Z < Deck.Min.Z || body.Max.Z > Deck.Max.Z)
                    errors.EntityError(id, pilot, "Place the pilot within the deck length.", "center.z");
                if (walls.Any(body.Overlaps))
                    errors.EntityError(id, pilot, "Place the pilot outside walls.", "center");
            }
            if (entity.Has<ExitGate>())
            {
                roles++;
                if (++gates > 1) errors.EntityError(id, gate, "Expected exactly one gate.");
                var p = entity.Get<ExitGate>().Position;
                CheckTrigger(id, gate, p, GateRadius);
                if (p.X - GateRadius < Deck.Min.X || p.X + GateRadius > Deck.Max.X)
                    errors.EntityError(id, gate, "Place the gate trigger within the deck width.", "position.x");
                if (p.Z - GateRadius < Deck.Min.Z || p.Z + GateRadius > Deck.Max.Z)
                    errors.EntityError(id, gate, "Place the gate trigger within the deck length.", "position.z");
            }
            if (entity.Has<Box3D>())
            {
                roles++;
                var box = entity.Get<Box3D>();
                if (++wallCount > 32) errors.EntityError(id, wall, "Place at most 32 walls.");
                else if (walls.Take(wallCount - 1).Any(box.Overlaps))
                    errors.EntityError(id, wall, "Walls must not overlap.", "center");
                if (box.Size.X is < .5f or > 9)
                    errors.EntityError(id, wall, "Expected width from 0.5 to 9.", "size.x");
                if (box.Size.Y is < .5f or > 4)
                    errors.EntityError(id, wall, "Expected height from 0.5 to 4.", "size.y");
                if (box.Size.Z is < .5f or > 4)
                    errors.EntityError(id, wall, "Expected depth from 0.5 to 4.", "size.z");
                if (box.Min.X < Deck.Min.X || box.Max.X > Deck.Max.X)
                    errors.EntityError(id, wall, "Keep the whole wall between x = -5 and 5.", "center.x");
                if (box.Min.Y != 0)
                    errors.EntityError(id, wall, "Place the wall on the deck at half its height.", "center.y");
                if (box.Center.Z is < -27 or > -2)
                    errors.EntityError(id, wall, "Expected z from -27 to -2.", "center.z");
            }
            if (entity.Has<PowerCore>())
            {
                roles++;
                var item = entity.Get<PowerCore>();
                var p = item.Position;
                if (++cores > 32) errors.EntityError(id, core, "Place at most 32 cores.");
                else if (!locations.Add((p.X, p.Z)))
                    errors.EntityError(id, core, "Each core needs a distinct x and z location.", "position");
                if (item.Taken) errors.EntityError(id, core, "Cores must start untaken.", "taken");
                CheckTrigger(id, core, p, CoreRadius);
                if (Math.Abs(p.X) > 4.5f)
                    errors.EntityError(id, core, "Expected x from -4.5 to 4.5.", "position.x");
                if (p.Z is < -28 or > -1)
                    errors.EntityError(id, core, "Expected z from -28 to -1.", "position.z");
            }
            if (roles > 1 || roles == 0 && !errors.HasInputErrors)
                errors.EntityError(id, null, "Give each entity exactly one role: pilot, gate, wall or core.");
        }
        if (errors.HasInputErrors) return;
        if (pilots == 0) errors.EntitiesError("Expected exactly one pilot.");
        if (gates == 0) errors.EntitiesError("Expected exactly one gate.");
        if (cores == 0) errors.EntitiesError("Place at least one core.");

        void CheckTrigger(string id, string name, Vector3 position, float radius)
        {
            if (position.Y is < .5f or > 1.5f)
                errors.EntityError(id, name, "Expected y from 0.5 to 1.5.", "position.y");
            if (walls.Any(w => w.TouchesSphere(position, radius)))
                errors.EntityError(id, name, "Keep the trigger clear of all walls.", "position");
        }
    }

    private Box3D[] BuildSolids() => [Deck, .. World.Components<Box3D>()];

    protected override void OnRestored()
    {
        _ = Progress;
        Player = World.Components<BoxBody3D>().Single();
        _ = World.Components<ExitGate>().Single();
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
            if (core.Taken || !Player.Bounds.TouchesSphere(core.Position, CoreRadius)) continue;
            core.Taken = true;
            progress.Collected++;
        }
        if (Player.Center.Y < -2.5f) progress.Status = Flight.Fell;
        else if (progress.Collected == Total && Player.Bounds.TouchesSphere(Gate, GateRadius)) progress.Status = Flight.Won;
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
