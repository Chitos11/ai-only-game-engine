namespace Starter;

internal sealed partial class Demo
{
    private bool Clear(int x, int y) =>
        x >= 0 && x <= 9 && y >= 0 && y <= 3 && !Wall.At(x, y);

    private Cell? Crate(int x, int y)
    {
        if (A.At(x, y)) return A;
        if (B.At(x, y)) return B;
        return null;
    }

    private void Move(Input input)
    {
        int dx = input.Left ? -1 : input.Right ? 1 : 0;
        int dy = dx != 0 ? 0 : input.Up ? -1 : input.Down ? 1 : 0;
        int x = Player.X + dx;
        int y = Player.Y + dy;
        if (!Clear(x, y))
            return;

        var box = Crate(x, y);
        if (box != null && (dx == 0 || !Push(box, dx)))
            return;
        Player.Set(x, y);
    }

    private bool Push(Cell first, int dx)
    {
        var chain = new List<Cell> { first };
        while (Crate(chain[^1].X + dx, first.Y) is Cell next)
            chain.Add(next);

        int end = chain[^1].X + dx;
        if (!Clear(end, first.Y))
            return false;

        foreach (var box in chain)
            box.X += dx;
        return true;
    }

    private void Patrol()
    {
        if (Enemy.X == 8)
            Round.Heading = -1;
        if (Enemy.X == 4)
            Round.Heading = 1;
        Enemy.X += Round.Heading;
    }
}
