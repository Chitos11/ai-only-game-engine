using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right);
internal sealed class Position { public int X { get; set; } }
internal sealed record Rules([property: ComponentRange(1, 500)] int Goal);

internal sealed class Demo : Simulation<Input>
{
    private readonly string _scene;
    private Position Player => World.Read<Position>()[0];
    public int X => Player.X;
    public int Goal => World.GetResource<Rules>().Goal;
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
        LoadScene(scene, (world, errors) =>
        {
            if (errors.HasInputErrors) return;
            if (!world.HasResource<Rules>())
                errors.ResourceError("starter.rules", "Provide a goal from 1 to 500.");
            if (world.Entities.Count != 1)
                errors.EntitiesError("Provide exactly one player.");
            else if (!world.Entities[0].Has<Position>())
                errors.EntityError(world.Entities[0].Id, "starter.position", "Provide a starting position.");
        });
    }

    public Demo Restart() => RestartScenes() ? this : new(_scene);

    protected override void Update(Input input)
    {
        if (input.Right) Player.X++;
    }

    public object Snapshot(string? id)
    {
        if (id != null) World.Find(id);
        return new { x = X, goal = Goal, won = Finished };
    }
}
