using System.Text.Json;
using Engine.Core;
using Sunpost;

internal static class PilotObserve
{
    public static void Main(string[] args)
    {
        var failed = new HashSet<string>();
        CourierGame Place(float x, float y = 137, float speed = 0, int tick = 0, bool ferry = true)
        {
            var game = CourierGame.Load(args[ferry ? 1 : 0]);
            for (int i = 0; i < tick; ++i) game.Step(default);
            game.Player.Center = new(x, y);
            game.Player.Velocity = new(0, speed);
            return game;
        }

        bool Close(float x, float y) => Math.Abs(x - y) <= .001f;
        bool Standing(CourierGame g, float x) => g.Grounded && Close(g.Player.Center.X, x) &&
            Close(g.Player.Center.Y, 137) && Close(g.Player.Velocity.Y, 0);

        foreach (var (tick, x, dx) in new[] { (0, 200, 1), (48, 232, -1), (96, 201, 1) })
        {
            var ride = Place(x, tick: tick);
            ride.Step(default);
            if (!Standing(ride, x + dx)) failed.Add("carry");
            ride.Step(new Control(-1, false));
            if (!Standing(ride, x + 2 * dx - 2)) failed.Add("carry");
        }
        var land = Place(202, 136, 180);
        land.Step(default);
        if (!Standing(land, 202)) failed.Add("landing");
        var wall = Place(235, tick: 43);
        wall.Step(default);
        if (!Standing(wall, 235)) failed.Add("wall");
        var leave = Place(208);
        leave.Step(new Control(1, false));
        if (leave.Grounded || leave.Player.Center.Y <= 137) failed.Add("exit");
        var jump = Place(200);
        jump.Step(new Control(0, true));
        if (jump.Grounded || jump.Player.Center.Y >= 137 || !Close(jump.Player.Center.X, 200)) failed.Add("jump");
        var up = Place(204, 139, -180);
        up.Step(default);
        if (up.Grounded || up.Player.Center.Y >= 137) failed.Add("below");
        var old = Place(202, ferry: false);
        old.Step(default);
        if (old.Grounded || old.Player.Center.Y <= 137) failed.Add("legacy");
        foreach (var (path, status) in new[] { (args[2], Delivery.Delivered), (args[3], Delivery.Fell) })
        {
            var game = CourierGame.Load(args[0]);
            foreach (var part in Replay<Control>.Read(path).Inputs)
                for (int t = 0; t < part.Ticks; t++) game.Step(part.Input);
            if (game.Status != status) failed.Add("legacy");
        }
        Console.WriteLine(JsonSerializer.Serialize(new { failed }));
    }
}
