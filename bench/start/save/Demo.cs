using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right = false, bool Left = false);
internal sealed class Position { public int X { get; set; } }
internal sealed record Rules([property: ComponentRange(1, 500)] int Goal);

internal sealed class Demo : Simulation<Input>
{
    private readonly string _scene;
    private Position Player => World.Read<Position>()[0];
    public int X => Player.X;
    public int Goal => World.GetResource<Rules>().Goal;
    public int Distance => 0;
    public override bool Finished => X >= Goal;

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Position>("starter.position");
        registry.RegisterResource<Rules>("starter.rules");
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
        int direction = input.Left ? -1 : input.Right ? 1 : 0;
        Player.X = Math.Clamp(X + direction, 0, Goal);
    }

    public object Snapshot(string? id)
    {
        if (id != null) World.Find(id);
        return new { x = X, goal = Goal, won = Finished, distance = Distance };
    }
}
