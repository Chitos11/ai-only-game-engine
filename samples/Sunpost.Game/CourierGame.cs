using System.Numerics;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.TwoD;

namespace Sunpost;

public sealed record Route(int TimeLimit, string[] Rows);
public sealed record Journey(Route Route, Segment<Control>[] Inputs);
public enum Delivery { Running, Delivered, Fell, Late }

public readonly record struct Control
{
    public int X { get; }
    public bool Jump { get; }
    [JsonConstructor]
    public Control(int x, bool jump)
    {
        if (x is < -1 or > 1) throw new InvalidDataException("x must be -1, 0 or 1.");
        X = x;
        Jump = jump;
    }
}

public sealed class Letter(Vector2 position)
{
    public Vector2 Position { get; } = position;
    public bool Taken { get; internal set; }
}

public sealed class CourierGame : SystemSimulation<Control>
{
    public Route Route { get; }
    public TileMap2D Map { get; }
    public Camera2D Camera { get; } = new(new(320, 192));
    public BoxBody2D Player { get; }
    public Vector2 Destination { get; }
    public int Facing { get; private set; } = 1;
    public bool Grounded { get; private set; }
    public int Taken { get; private set; }
    public int Total => World.Read<Letter>().Length;
    public Delivery Status { get; private set; }
    public override bool Finished => Status != Delivery.Running;
    public long TicksLeft => Route.TimeLimit * TickRate - Tick;
    private int _grace, _buffer;
    private bool _held;

    public CourierGame(Route route) : base(60)
    {
        if (route.TimeLimit is < 1 or > 600) throw new InvalidDataException("timeLimit must be 1..600 seconds.");
        Route = route;
        Map = new TileMap2D(route.Rows, 16);
        if (route.Rows.Any(row => row.Any(c => !"#.*PF".Contains(c))))
            throw new InvalidDataException("Map accepts # . * P F only.");
        var starts = Map.Find('P').ToArray();
        var ends = Map.Find('F').ToArray();
        if (starts.Length != 1 || ends.Length != 1)
            throw new InvalidDataException("Expected one start P and one destination F.");
        Destination = ends[0];
        Player = new(starts[0] + Vector2.UnitY, new(10, 14));
        World.Spawn("courier").Add(Player);
        World.Spawn("postbox").Add(Destination);
        int i = 0;
        foreach (var position in Map.Find('*')) World.Spawn($"letter-{++i}").Add(new Letter(position));
        if (Total == 0) throw new InvalidDataException("Place at least one letter * on the map.");
        Grounded = Map.Solids.ToArray().Any(tile => tile.Contains(Player.Center + new Vector2(0, 7)));
        Track();
        AddSystem(Move);
        AddSystem(_ => Track());
        AddSystem(_ => Deliver());
    }

    private void Move(Control input)
    {
        if (input.X != 0) Facing = input.X;
        _grace = Grounded ? 5 : Math.Max(0, _grace - 1);
        _buffer = input.Jump && !_held ? 6 : Math.Max(0, _buffer - 1);
        _held = input.Jump;
        float vertical = Player.Velocity.Y;
        if (_buffer > 0 && _grace > 0)
        {
            vertical = -240;
            _buffer = _grace = 0;
        }
        Player.Velocity = new(input.X * 120, Math.Min(360, vertical + 720 * DeltaSeconds));
        Grounded = Player.Move(Map.Solids, DeltaSeconds).HasFlag(Contact2D.Down);
        Player.Center = new(Math.Clamp(Player.Center.X, 5, Map.Size.X - 5), Player.Center.Y);
    }

    private void Track() => Camera.Follow(Player.Center + new Vector2(48, -22), new(0, 0, Map.Size.X, Map.Size.Y));

    private void Deliver()
    {
        foreach (var letter in World.Read<Letter>())
        {
            if (letter.Taken || Vector2.DistanceSquared(Player.Center, letter.Position) > 14 * 14) continue;
            letter.Taken = true;
            Taken++;
        }
        if (Player.Center.Y > Map.Size.Y + 8) Status = Delivery.Fell;
        else if (Taken == Total && Vector2.DistanceSquared(Player.Center, Destination) <= 14 * 14)
            Status = Delivery.Delivered;
        else if (TicksLeft == 1) Status = Delivery.Late;
    }

    public Journey Save(Recording<Control> tape)
    {
        if (tape.Ticks != Tick) throw new InvalidOperationException("Input history does not cover the current tick.");
        return new(Route, tape.Segments.ToArray());
    }

    public static CourierGame Resume(Route current, Journey saved, out Recording<Control> tape)
    {
        if (GameJson.Write(current) != GameJson.Write(saved.Route))
            throw new InvalidDataException("The save belongs to a different route.");
        var game = new CourierGame(current);
        tape = new();
        foreach (var part in saved.Inputs)
        {
            if (part.Ticks < 1 || part.Ticks > game.TicksLeft)
                throw new InvalidDataException("Invalid saved input duration.");
            for (int i = 0; i < part.Ticks; i++)
            {
                if (game.Finished) throw new InvalidDataException("Unexpected input after the last tick.");
                game.Step(part.Input);
                tape.Append(part.Input);
            }
        }
        return game;
    }

    public object Snapshot(string? id)
    {
        IEnumerable<Entity> selection = id == null ? World.Entities : [World.Find(id)];
        return new
        {
            Status, Taken, Total, Grounded, TicksLeft, cameraX = Camera.Center.X, cameraY = Camera.Center.Y,
            entities = selection.Select(e =>
            {
                bool letter = e.Has<Letter>();
                var p = letter ? e.Get<Letter>().Position : e.Has<BoxBody2D>() ? Player.Center : Destination;
                return new { e.Id, p.X, p.Y, taken = letter && e.Get<Letter>().Taken };
            })
        };
    }
}
