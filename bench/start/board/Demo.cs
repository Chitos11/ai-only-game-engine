using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right = false, bool Left = false, bool Up = false, bool Down = false);

internal sealed class Tile
{
    public int X { get; set; }
    public int Y { get; set; }
    public bool Taken { get; set; }

    public bool At(Tile other) => X == other.X && Y == other.Y;

    public void MoveTo(int x, int y)
    {
        X = x;
        Y = y;
    }
}

internal sealed class Delivery
{
    public int Lives { get; set; } = 2;
    public int Score { get; set; }
    public int Heading { get; set; } = 1;
    public bool Won { get; set; }
    public bool HasCheckpoint { get; set; }
    public bool StoredPickup { get; set; }
}

internal sealed class Demo : Simulation<Input>
{
    private readonly string _scene;
    private Delivery Round => World.GetResource<Delivery>();
    private Tile TileAt(string name) => World.Find(name).Get<Tile>();
    private Tile Battery => TileAt("battery");
    private Tile Wall => TileAt("wall");
    private Tile Exit => TileAt("exit");
    public Tile Player => TileAt("player");
    public Tile Enemy => TileAt("enemy");
    public int Score => Round.Score;
    public int Lives => Round.Lives;
    public bool Won => Round.Won;
    public override bool Finished => Won || Lives == 0;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Tile>("delivery.tile");
        registry.RegisterResource<Delivery>("delivery.round");
    }

    public Demo(string scene) : base(60)
    {
        _scene = scene;
        RegisterComponents(Components);
        LoadScene(scene);
    }

    public Demo Restart() => new(_scene);

    protected override void Update(Input input)
    {
        Walk(input);
        bool hit = Player.At(Enemy);
        Patrol();
        if (hit || Player.At(Enemy))
        {
            Caught();
            return;
        }
        Collect();
        Remember();
        Round.Won = Player.At(Exit);
    }

    private void Walk(Input input)
    {
        int dx = input.Left ? -1 : input.Right ? 1 : 0;
        int dy = dx != 0 ? 0 : input.Up ? -1 : input.Down ? 1 : 0;
        int x = Math.Clamp(Player.X + dx, 0, 8);
        int y = Math.Clamp(Player.Y + dy, 0, 2);
        if (x != Wall.X || y != Wall.Y)
            Player.MoveTo(x, y);
    }

    private void Patrol()
    {
        if (Enemy.X == 6)
            Round.Heading = -1;
        else if (Enemy.X == 4)
            Round.Heading = 1;
        Enemy.X += Round.Heading;
    }

    private void Collect()
    {
        if (!Player.At(Battery) || Battery.Taken)
            return;
        Battery.Taken = true;
        Round.Score++;
    }

    private void Remember()
    {
        if (Round.HasCheckpoint || !Player.At(Battery))
            return;
        Round.HasCheckpoint = true;
        Round.StoredPickup = Battery.Taken;
    }

    private void Caught()
    {
        Round.Lives--;
        if (Lives == 0)
            return;
        if (Round.HasCheckpoint)
            Player.MoveTo(Battery.X, Battery.Y);
        else
            Player.MoveTo(0, 1);
        Battery.Taken = Round.StoredPickup;
    }

    public object Snapshot(string? id)
    {
        var tile = id == null ? Player : TileAt(id);
        return new { tile.X, tile.Y, Score, Lives, Won, enemyX = Enemy.X };
    }
}
