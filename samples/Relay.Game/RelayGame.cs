using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.TwoD;

namespace Relay;

public enum Kind { Ship, Node, Drone }
public enum Outcome { Running, Won, Hit, Timeout }
public readonly record struct Move
{
    public int X { get; }
    public int Y { get; }

    [JsonConstructor]
    public Move(int x, int y)
    {
        if (x is < -1 or > 1 || y is < -1 or > 1)
            throw new InvalidDataException("Input axes x and y must each be -1, 0 or 1.");
        X = x;
        Y = y;
    }
}

public sealed record RelayRules(
    [property: ComponentRange(1, 3600)] int TimeLimitSeconds,
    [property: ComponentRange(1, 600)] int Speed);

public struct Actor
{
    [JsonConstructor]
    public Actor(Kind kind, bool collected = false) => (Kind, Collected) = (kind, collected);

    public Kind Kind { get; }
    public bool Collected { get; internal set; }
}

public sealed class RelayProgress
{
    public int Collected { get; set; }
    public Outcome Status { get; set; }
    public string? HitBy { get; set; }
}

public sealed class RelayGame : SystemSimulation<Move>
{
    private readonly ComponentAction<Actor, CircleBody2D> _contact;
    private readonly string _sceneJson;
    private readonly string _shipId;
    private RelayProgress Progress => World.GetResource<RelayProgress>();
    public IEnumerable<Entity> Actors => World.Entities.Where(IsActor);
    public Bounds2D Area { get; } = new(1120, 560);
    public RelayRules Rules => World.GetResource<RelayRules>();
    public CircleBody2D Ship { get; private set; }
    public int Total { get; }
    public int Collected => Progress.Collected;
    public Outcome Status => Progress.Status;
    public string? HitBy => Progress.HitBy;
    public long TicksLeft => Rules.TimeLimitSeconds * TickRate - Tick;
    public override bool Finished => Status != Outcome.Running;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Actor>("relay.actor");
        registry.Register<CircleBody2D>("engine.circle2d");
        registry.RegisterResource<RelayRules>("relay.rules");
        registry.RegisterResource<RelayProgress>("relay.progress", runtimeOnly: true);
        RandomStreams.Register(registry);
    }

    public static RelayGame Load(string path) => new(File.ReadAllText(path));
    public RelayGame Restart() => new(_sceneJson);

    public RelayGame(string sceneJson) : base(60)
    {
        RegisterComponents(Components);
        LoadScene(sceneJson, Validate);
        _sceneJson = sceneJson;
        World.AddResource(new RelayProgress());
        var ship = Actors.Single(e => e.Get<Actor>().Kind == Kind.Ship);
        _shipId = ship.Id;
        Ship = ship.Get<CircleBody2D>();
        Total = World.Components<Actor>().Count(a => a.Kind == Kind.Node);

        _contact = ResolveContact;
        AddSystem(ApplyInput);
        AddSystem(_ => Area.Move(World, DeltaSeconds));
        AddSystem(_ => World.ForEach(_contact));
        AddSystem(_ => CheckOutcome());
    }

    private void Validate(World world, SceneValidation errors)
    {
        const string actor = "relay.actor", circle = "engine.circle2d";
        if (!errors.HasInputErrors && !world.HasResource<RelayRules>())
            errors.ResourceError("relay.rules", "RELAY requires timeLimitSeconds and speed.");

        int ships = 0, nodes = 0;
        bool allActors = !errors.HasInputErrors;
        foreach (var entity in world.Entities)
        {
            string id = entity.Id;
            if (!entity.Has<Actor>())
            {
                allActors = false;
                if (!errors.HasInputErrors) errors.EntityError(id, actor, "Expected a RELAY actor.");
            }
            else
            {
                var item = entity.Get<Actor>();
                if (item.Kind == Kind.Ship && ++ships > 1)
                    errors.EntityError(id, actor, "Expected exactly one ship.", "kind");
                if (item.Kind == Kind.Node) nodes++;
                if (item.Collected)
                    errors.EntityError(id, actor, "Actors must start uncollected.", "collected");
            }

            if (!entity.Has<CircleBody2D>())
            {
                if (!errors.HasInputErrors) errors.EntityError(id, circle, "Expected a circle body.");
                continue;
            }
            var body = entity.Get<CircleBody2D>();
            if (!Area.Contains(body))
                errors.EntityError(id, circle, "Place the whole circle inside the play area.", "position");
            if (entity.Has<Actor>() && entity.Get<Actor>().Kind != Kind.Drone && body.Velocity != Vector2.Zero)
                errors.EntityError(id, circle, "Only drones can move at spawn.", "velocity");
            if (Math.Abs(body.Velocity.X) > 600)
                errors.EntityError(id, circle, "Expected velocity from -600 to 600.", "velocity.x");
            if (Math.Abs(body.Velocity.Y) > 600)
                errors.EntityError(id, circle, "Expected velocity from -600 to 600.", "velocity.y");
        }
        if (allActors && ships == 0) errors.EntitiesError("Expected exactly one ship.");
        if (allActors && nodes == 0) errors.EntitiesError("At least one node is required.");
    }

    private static bool IsActor(Entity entity) => entity.Has<Actor>() && entity.Has<CircleBody2D>();

    protected override void OnRestored()
    {
        _ = Progress;
        _ = Rules;
        var ship = World.Find(_shipId);
        if (ship.Get<Actor>().Kind != Kind.Ship) throw new InvalidDataException("Expected the RELAY ship.");
        Ship = ship.Get<CircleBody2D>();
    }

    private void ApplyInput(Move input)
    {
        var direction = new Vector2(input.X, input.Y);
        Ship.Velocity = direction == Vector2.Zero ? direction : Vector2.Normalize(direction) * Rules.Speed;
    }

    private void ResolveContact(Entity entity, ref Actor actor, ref CircleBody2D body)
    {
        if (Finished || actor.Kind == Kind.Ship || actor.Collected || !Ship.Touches(body)) return;
        if (actor.Kind == Kind.Drone)
        {
            Progress.Status = Outcome.Hit;
            Progress.HitBy = entity.Id;
            return;
        }
        actor.Collected = true;
        Progress.Collected++;
    }

    private void CheckOutcome()
    {
        if (Collected == Total) Progress.Status = Outcome.Won;
        else if (TicksLeft == 1) Progress.Status = Outcome.Timeout;
    }

    public object Snapshot(string? id)
    {
        IEnumerable<Entity> selection = Actors;
        if (id != null)
        {
            var actor = World.Find(id);
            if (!IsActor(actor)) throw new KeyNotFoundException($"'{id}' is not a RELAY actor.");
            selection = [actor];
        }
        return new
        {
            Status, HitBy, TicksLeft, Collected, Total,
            entities = selection.Select(entity =>
            {
                var body = entity.Get<CircleBody2D>();
                var actor = entity.Get<Actor>();
                return new
                {
                    entity.Id, actor.Kind, actor.Collected, body.Position.X, body.Position.Y,
                    vx = body.Velocity.X, vy = body.Velocity.Y, body.Radius
                };
            })
        };
    }
}
