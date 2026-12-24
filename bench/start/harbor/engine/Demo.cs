using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right = false, bool Left = false, bool Up = false, bool Down = false);

internal sealed class Cell
{
    public int X { get; set; }
    public int Y { get; set; }
    public bool Taken { get; set; }

    public bool At(int x, int y) => x == X && y == Y;

    public void Set(int x, int y)
    {
        X = x;
        Y = y;
    }
}

internal sealed class Shift
{
    public int Turn { get; set; }
    public int Heading { get; set; } = 1;
    public int Score { get; set; }
    public int Key { get; set; }
    public bool Won { get; set; }
    public bool Lost { get; set; }
}

internal sealed partial class Demo : Simulation<Input>
{
    private readonly string _scene;
    private Shift Round => World.GetResource<Shift>();
    private Cell At(string id) => World.Find(id).Get<Cell>();
    public Cell Player => At("player");
    public Cell Enemy => At("enemy");
    public Cell A => At("a");
    public Cell B => At("b");
    private Cell Wall => At("wall");
    private Cell Star => At("star");
    public int Score => Round.Score;
    public int Key => Round.Key;
    public bool Won => Round.Won;
    public bool Lost => Round.Lost;
    public override bool Finished => Won || Lost;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Cell>("port.cell");
        registry.RegisterResource<Shift>("port.shift");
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
        Round.Turn++;
        Move(input);
        if (!Contact())
            Patrol();
        if (Contact())
        {
            Round.Lost = true;
            return;
        }
        Collect();
        Round.Won = On(At("exit"));
    }

    private bool On(Cell cell) => cell.At(Player.X, Player.Y);
    private bool Contact() => On(Enemy);

    private void Collect()
    {
        if (On(Star) && !Star.Taken)
        {
            Star.Taken = true;
            Round.Score++;
        }
    }

    public object Snapshot(string? id)
    {
        var cell = id == null ? Player : At(id);
        return new { cell.X, cell.Y, Score, Key, Won, Lost, droneX = Enemy.X, droneY = Enemy.Y,
                     crateA = A.X, crateB = B.X };
    }
}
