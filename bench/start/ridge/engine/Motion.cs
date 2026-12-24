using Engine.TwoD;
using System.Numerics;

namespace Starter;

internal sealed partial class Demo
{
    private void Move(Input input)
    {
        float horizontal = input.Left ? -75 : input.Right ? 75 : 0;
        float vertical = Player.Velocity.Y;
        if (input.Up && Grounded)
            vertical = -120;
        vertical += 900 * DeltaSeconds;

        Player.Velocity = new Vector2(horizontal, vertical);
        var wall = At("wall");
        var floor = new Rect2D(wall.X - 32, wall.Y - 1, 64, 2);
        var contact = Player.Move([floor], DeltaSeconds);
        Clock.Grounded = contact.HasFlag(Contact2D.Down) || Player.Center.Y >= 39.9999f;
        if (Grounded)
            Player.Velocity = new Vector2(Player.Velocity.X, 0);
        Player.Center = new Vector2(Math.Clamp(Player.Center.X, Start.X, 36), Grounded ? 40 : Player.Center.Y);
    }

    private void Patrol()
    {
        float left = Exit.X - 10;
        if (Enemy.X >= left + 5)
            Clock.Facing = -1;
        if (Enemy.X <= left)
            Clock.Facing = 1;
        Enemy.X += Clock.Facing * 1.25f;
    }

    private bool Touches(Marker item)
    {
        return Vector2.Distance(Player.Center, item.Point) <= 0.5f;
    }

    private void Pickup()
    {
        if (Star.Taken || !Touches(Star))
            return;
        Star.Taken = true;
        Clock.Protect();
    }
}
