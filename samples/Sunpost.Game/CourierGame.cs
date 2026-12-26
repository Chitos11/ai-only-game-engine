using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Engine.Core;
using Engine.TwoD;

namespace Sunpost;

public sealed record CityMap([property: ComponentRange(1, 600)] int TimeLimit, string[] Rows)
{
    public TileMap2D Build() => new(Rows, 16);
}

public sealed record Postbox(Vector2 Position);
public sealed record Journey(JsonElement Scene, Segment<Control>[] Inputs)
{
    public const int Version = 2;
}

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

public sealed class Letter(Vector2 position, bool taken = false)
{
    public Vector2 Position { get; } = position;
    public bool Taken { get; internal set; } = taken;
}

public sealed class CourierProgress
{
    public int Facing { get; set; } = 1;
    public bool Grounded { get; set; }
    public int Taken { get; set; }
    public Delivery Status { get; set; }
    public int Grace { get; set; }
    public int Buffer { get; set; }
    public bool Held { get; set; }
}

public sealed class CourierGame : SystemSimulation<Control>
{
    private CourierProgress Progress => World.GetResource<CourierProgress>();
    private CityMap Layout => World.GetResource<CityMap>();
    public string SceneJson { get; }
    public TileMap2D Map { get; private set; }
    public Camera2D Camera { get; } = new(new(320, 192));
    public BoxBody2D Player { get; private set; }
    public Vector2 Destination => World.Read<Postbox>()[0].Position;
    public int Facing => Progress.Facing;
    public bool Grounded => Progress.Grounded;
    public int Taken => Progress.Taken;
    public int Total => World.Read<Letter>().Length;
    public Delivery Status => Progress.Status;
    public override bool Finished => Status != Delivery.Running;
    public long TicksLeft => Layout.TimeLimit * TickRate - Tick;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<BoxBody2D>("engine.boxbody2d");
        registry.Register<Postbox>("sunpost.postbox");
        registry.Register<Letter>("sunpost.letter");
        registry.RegisterResource<CityMap>("sunpost.map");
        registry.RegisterResource<CourierProgress>("sunpost.progress", runtimeOnly: true);
    }

    public static CourierGame Load(string path) => new(File.ReadAllText(path));
    public CourierGame Restart() => RestartScenes() ? this : new(SceneJson);

    public CourierGame(string sceneJson) : base(60)
    {
        RegisterComponents(Components);
        TileMap2D? map = null;
        LoadScene(sceneJson, (world, errors) =>
        {
            map = ValidateMap(world, errors);
            ValidateEntities(world, map, errors);
        });
        SceneJson = sceneJson;
        Map = map!;
        Player = World.Components<BoxBody2D>().Single();
        var feet = Player.Center + new Vector2(0, Player.Size.Y / 2);
        World.AddResource(new CourierProgress
        {
            Grounded = Map.Solids.ToArray().Any(tile => tile.Contains(feet))
        });
        Track();
        AddSystem(Move);
        AddSystem(_ => Track());
        AddSystem(_ => Deliver());
    }

    private static TileMap2D? ValidateMap(World world, SceneValidation errors)
    {
        const string name = "sunpost.map";
        if (!world.HasResource<CityMap>())
        {
            if (!errors.HasInputErrors) errors.ResourceError(name, "Provide the tile rows and time limit.");
            return null;
        }
        var layout = world.GetResource<CityMap>();
        var rows = layout.Rows;
        if (rows.Length == 0)
        {
            errors.ResourceError(name, "Provide at least one row.", "rows");
            return null;
        }
        bool valid = true;
        for (int i = 0; i < rows.Length; i++)
        {
            if (rows[i].Length == 0 || rows[i].Length != rows[0].Length)
            {
                errors.ResourceError(name, "Expected non-empty rows of equal width.", $"rows[{i}]");
                valid = false;
            }
            if (rows[i].Any(c => c is not ('#' or '.')))
            {
                errors.ResourceError(name, "Use # for walls and . for empty cells.", $"rows[{i}]");
                valid = false;
            }
        }
        return valid ? layout.Build() : null;
    }

    private static void ValidateEntities(World world, TileMap2D? map, SceneValidation errors)
    {
        const string body = "engine.boxbody2d", box = "sunpost.postbox", item = "sunpost.letter";
        int couriers = 0, boxes = 0, letters = 0;
        foreach (var entity in world.Entities)
        {
            int roles = 0;
            string id = entity.Id;
            if (entity.Has<BoxBody2D>())
            {
                roles++;
                if (++couriers > 1) errors.EntityError(id, body, "Expected exactly one courier.");
                var bounds = entity.Get<BoxBody2D>().Bounds;
                if (map != null && !Fits(map, bounds))
                    errors.EntityError(id, body, "Place the whole courier inside the map and outside walls.", "center");
            }
            if (entity.Has<Postbox>())
            {
                roles++;
                if (++boxes > 1) errors.EntityError(id, box, "Expected exactly one postbox.");
                CheckPoint(id, box, entity.Get<Postbox>().Position);
            }
            if (entity.Has<Letter>())
            {
                roles++;
                letters++;
                var letter = entity.Get<Letter>();
                if (letter.Taken) errors.EntityError(id, item, "Letters must start untaken.", "taken");
                CheckPoint(id, item, letter.Position);
            }
            if (roles > 1 || roles == 0 && !errors.HasInputErrors)
                errors.EntityError(id, null, "Give each entity exactly one role: courier, postbox or letter.");
        }
        if (errors.HasInputErrors) return;
        if (couriers == 0) errors.EntitiesError("Expected exactly one courier.");
        if (boxes == 0) errors.EntitiesError("Expected exactly one postbox.");
        if (letters == 0) errors.EntitiesError("Place at least one letter.");

        void CheckPoint(string id, string component, Vector2 p)
        {
            if (map != null && (p.X < 0 || p.Y < 0 || p.X >= map.Size.X || p.Y >= map.Size.Y ||
                map[(int)p.X / map.TileSize, (int)p.Y / map.TileSize] == '#'))
                errors.EntityError(id, component, "Choose an empty cell inside the map.", "position");
        }

        static bool Fits(TileMap2D map, Rect2D bounds)
        {
            if (bounds.X < 0 || bounds.Y < 0 || bounds.Right > map.Size.X || bounds.Bottom > map.Size.Y) return false;
            foreach (var tile in map.Solids)
                if (tile.Overlaps(bounds)) return false;
            return true;
        }
    }

    protected override void OnRestored()
    {
        _ = Progress;
        Map = Layout.Build();
        Player = World.Components<BoxBody2D>().Single();
        _ = World.Components<Postbox>().Single();
        Track();
    }

    private void Move(Control input)
    {
        var progress = Progress;
        if (input.X != 0) progress.Facing = input.X;
        progress.Grace = progress.Grounded ? 5 : Math.Max(0, progress.Grace - 1);
        progress.Buffer = input.Jump && !progress.Held ? 6 : Math.Max(0, progress.Buffer - 1);
        progress.Held = input.Jump;
        float vertical = Player.Velocity.Y;
        if (progress.Buffer > 0 && progress.Grace > 0)
        {
            vertical = -240;
            progress.Buffer = progress.Grace = 0;
        }
        Player.Velocity = new(input.X * 120, Math.Min(360, vertical + 720 * DeltaSeconds));
        progress.Grounded = Player.Move(Map.Solids, DeltaSeconds).HasFlag(Contact2D.Down);
        float halfWidth = Player.Size.X / 2;
        Player.Center = new(Math.Clamp(Player.Center.X, halfWidth, Map.Size.X - halfWidth), Player.Center.Y);
    }

    private void Track() => Camera.Follow(Player.Center + new Vector2(48, -22), new(0, 0, Map.Size.X, Map.Size.Y));

    private void Deliver()
    {
        var progress = Progress;
        foreach (var letter in World.Read<Letter>())
        {
            if (letter.Taken || Vector2.DistanceSquared(Player.Center, letter.Position) > 14 * 14) continue;
            letter.Taken = true;
            progress.Taken++;
        }
        if (Player.Center.Y > Map.Size.Y + 8) progress.Status = Delivery.Fell;
        else if (progress.Taken == Total && Vector2.DistanceSquared(Player.Center, Destination) <= 14 * 14)
            progress.Status = Delivery.Delivered;
        else if (TicksLeft == 1) progress.Status = Delivery.Late;
    }

    public Journey Save(Recording<Control> tape)
    {
        if (tape.Ticks != Tick) throw new InvalidOperationException("Input history does not cover the current tick.");
        return new(JsonElement.Parse(SceneJson), tape.Segments.ToArray());
    }

    public static CourierGame Resume(string current, Journey saved, out Recording<Control> tape)
    {
        var game = new CourierGame(current);
        if (!JsonElement.DeepEquals(JsonElement.Parse(current), saved.Scene))
            throw new InvalidDataException("The save belongs to a different scene.");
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
