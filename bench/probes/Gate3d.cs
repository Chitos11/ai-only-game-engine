using System.Text.Json;
using Engine.Core;
using Skyway;

internal static class PilotObserve
{
    public static void Main(string[] args)
    {
        const float tolerance = .0001f;
        var failed = new HashSet<string>();
        void Travel(string label, float start, int x, int z, float endX, float endZ, bool fast = false)
        {
            var game = SkyGame.Load(args[0]);
            game.Player.Center = new(0, .5f, start);
            var drive = new Drive(x, z);
            if (fast)
            {
                using var file = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(
                    new[] { new { ticks = 1, input = new { x, z, fast } } }));
                try { drive = Replay<Drive>.Read(file).Inputs.Single().Input; }
                catch (InvalidDataException) { failed.Add("fast"); return; }
            }
            game.Step(drive);
            var p = game.Player.Center;
            if (Math.Abs(p.Z - endZ) > tolerance || Math.Abs(p.X - endX) > tolerance
                || Math.Abs(p.Y - .5f) > tolerance || game.Finished) failed.Add(label);
        }

        Travel("reverse", -2.05f, 0, 1, 0, -2);
        Travel("reverse", -2, 1, 1, .1f / MathF.Sqrt(2), -2);
        Travel("forward", -1.95f, 0, -1, 0, -2.05f);
        Travel("forward", -2, 0, -1, 0, -2.1f);
        Travel("free", -3, 0, 1, 0, -2.9f);
        Travel("free", -.5f, 0, 1, 0, -.4f);
        Travel("fast", -5, 0, 1, 0, -2, true);
        Travel("fast", -3, 1, 1, MathF.Sqrt(8), -2, true);
        Travel("forward", 0, 0, -1, 0, -4, true);
        foreach (var (path, status) in new[] { (args[1], Flight.Won), (args[2], Flight.Fell) })
        {
            var game = SkyGame.Load(args[0]);
            foreach (var part in Replay<Drive>.Read(path).Inputs)
                for (int t = 0; t < part.Ticks; t++) game.Step(part.Input);
            if (game.Status != status) failed.Add("legacy");
        }
        Console.WriteLine(JsonSerializer.Serialize(new { failed }));
    }
}
