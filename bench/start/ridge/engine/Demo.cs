using Engine.Core;
using Engine.TwoD;
using System.Numerics;

namespace Starter;

internal readonly record struct Input(bool Right = false, bool Left = false, bool Up = false, bool Pause = false);

internal sealed class Marker
{
    public float X { get; set; }
    public float Y { get; set; }
    public bool Taken { get; set; }
    public Vector2 Point => new(X, Y);
}

internal sealed class Hike
{
    public int Stage { get; set; } = 1;
    public int Score { get; set; }
    public int Facing { get; set; } = 1;
    public bool Won { get; set; }
    public bool Lost { get; set; }
    public int Now { get; set; }
    public int Expires { get; set; }
    public bool Grounded { get; set; } = true;
    public int Shield => Math.Max(0, Expires - Now);

    public void Advance() => Now++;

    public void Protect()
    {
        Score++;
        Expires = Now + 18;
    }
}

internal sealed partial class Demo : Simulation<Input>
{
    private readonly string _scene;
    private Hike Clock => World.GetResource<Hike>();
    private Marker At(string name) => World.Find(name).Get<Marker>();
    private Marker Start => At("player");
    private Marker Star => At("star");
    private Marker Exit => At("exit");
    public Marker Enemy => At("enemy");
    public BoxBody2D Player => World.Read<BoxBody2D>()[0];
    public int Stage => Clock.Stage;
    public int Score => Clock.Score;
    public int Shield => Clock.Shield;
    public bool Grounded => Clock.Grounded;
    public bool Won => Clock.Won;
    public bool Lost => Clock.Lost;
    public override bool Finished => Won || Lost;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Marker>("cliff.cell");
        registry.RegisterResource<Hike>("cliff.hike");
        registry.Register<BoxBody2D>("cliff.body");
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
        if (input.Pause) return;
        Clock.Advance();
        Move(input);
        Patrol();
        Pickup();

        if (Touches(Enemy) && Shield == 0)
        {
            Clock.Lost = true;
            return;
        }
        if (Grounded && Player.Center.X >= Exit.X - 0.0001f)
            Clock.Won = true;
    }

    public object Snapshot(string? id)
    {
        var point = id == null || id == "player" ? Player.Center : At(id).Point;
        // Keep the CLI's exact JSON checks stable below one ten-thousandth of a unit.
        return new { X = MathF.Round(point.X, 4), Y = MathF.Round(point.Y, 4),
                     Stage, Score, Shield, Grounded, Won, Lost, droneX = Enemy.X };
    }
}
