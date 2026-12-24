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

public sealed record Spawn(string Id, Kind Kind, int X, int Y, int Vx = 0, int Vy = 0);
public sealed record Level(int TimeLimitSeconds, int Speed, Spawn[] Entities);

public struct Actor(Kind kind)
{
    public Kind Kind { get; } = kind;
    public bool Collected { get; internal set; }
}

public sealed class RelayGame : SystemSimulation<Move>
{
    private readonly ComponentAction<Actor, CircleBody2D> _contact;
    public IEnumerable<Entity> Actors => World.Entities.Where(IsActor);
    public Bounds2D Area { get; } = new(1120, 560);
    public Level Level { get; }
    public CircleBody2D Ship { get; }
    public int Total { get; }
    public int Collected { get; private set; }
    public Outcome Status { get; private set; }
    public string? HitBy { get; private set; }
    public long TicksLeft => Level.TimeLimitSeconds * TickRate - Tick;
    public override bool Finished => Status != Outcome.Running;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Actor>("relay.actor");
        registry.Register<CircleBody2D>("engine.circle2d");
    }

    public RelayGame(Level level) : base(60)
    {
        RegisterComponents(Components);
        if (level.TimeLimitSeconds is < 1 or > 3600 || level.Speed is < 1 or > 600)
            throw new InvalidDataException("timeLimitSeconds must be 1..3600 and speed 1..600.");
        Level = level;
        foreach (var item in level.Entities)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Id))
                throw new InvalidDataException("Each entity needs a non-empty id.");
            if (item.Vx is < -600 or > 600 || item.Vy is < -600 or > 600 ||
                (item.Kind != Kind.Drone && (item.Vx != 0 || item.Vy != 0)))
                throw new InvalidDataException($"'{item.Id}' has invalid velocity. Only drones move at spawn, up to 600 per axis.");

            float radius = item.Kind switch { Kind.Ship => 14, Kind.Node => 14, Kind.Drone => 17,
                _ => throw new InvalidDataException($"Unknown kind for '{item.Id}'.") };
            var body = new CircleBody2D(new(item.X, item.Y), radius,
                item.Kind == Kind.Drone ? EdgeMode.Bounce : EdgeMode.Clamp)
            {
                Velocity = new(item.Vx, item.Vy)
            };
            if (!Area.Contains(body))
                throw new InvalidDataException($"'{item.Id}' is outside the play area.");
            World.Spawn(item.Id).Add(body).Add(new Actor(item.Kind));
        }

        var ships = World.Entities.Where(e => e.Get<Actor>().Kind == Kind.Ship).ToArray();
        if (ships.Length != 1) throw new InvalidDataException("Expected exactly one ship.");
        Ship = ships[0].Get<CircleBody2D>();
        Total = World.Components<Actor>().Count(a => a.Kind == Kind.Node);
        if (Total == 0) throw new InvalidDataException("At least one node is required.");

        _contact = ResolveContact;
        AddSystem(ApplyInput);
        AddSystem(_ => Area.Move(World, DeltaSeconds));
        AddSystem(_ => World.ForEach(_contact));
        AddSystem(_ => CheckOutcome());
    }

    private static bool IsActor(Entity entity) => entity.Has<Actor>() && entity.Has<CircleBody2D>();

    private void ApplyInput(Move input)
    {
        var direction = new Vector2(input.X, input.Y);
        Ship.Velocity = direction == Vector2.Zero ? direction : Vector2.Normalize(direction) * Level.Speed;
    }

    private void ResolveContact(Entity entity, ref Actor actor, ref CircleBody2D body)
    {
        if (Finished || actor.Kind == Kind.Ship || actor.Collected || !Ship.Touches(body)) return;
        if (actor.Kind == Kind.Drone)
        {
            Status = Outcome.Hit;
            HitBy = entity.Id;
            return;
        }
        actor.Collected = true;
        Collected++;
    }

    private void CheckOutcome()
    {
        if (Collected == Total) Status = Outcome.Won;
        else if (TicksLeft == 1) Status = Outcome.Timeout;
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
