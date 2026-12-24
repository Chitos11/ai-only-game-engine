using Engine.Core;

public sealed class Runner() : Simulation<int>(60)
{
    public int Cell { get; private set; }
    public int Score { get; private set; }
    public bool Won => Cell == 8;
    public override bool Finished => Won;

    protected override void Update(int direction)
    {
        Cell = Math.Clamp(Cell + direction, 0, 8);
        if (Cell == 2 && Score == 0)
            Score++;
    }
}
