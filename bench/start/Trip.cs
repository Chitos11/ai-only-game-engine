using Engine.Core;

public sealed class Route
{
    public int Cell { get; set; }
}

public sealed class Trip : Simulation<int>
{
    public Trip() : base(60)
    {
        Components.RegisterResource<Route>("trip.route");
        World.AddResource(new Route());
    }

    private Route Route => World.GetResource<Route>();
    public int Cell => Route.Cell;
    public int Distance => 0;
    public override bool Finished => Cell == 8;

    protected override void Update(int direction)
    {
        Route.Cell = Math.Clamp(Cell + direction, 0, 8);
    }
}
