// Local comparison only. Build this same probe against each revision, then
// compare both output files byte for byte. Do not use wall time as a CI gate.
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.Loader;
using Engine.Core;
using Engine.TwoD;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args is ["compare", var prefix])
{
    using var queries = File.CreateText(prefix + "-queries.txt");
    using var paths = File.CreateText(prefix + "-paths.txt");
    Queries(queries);
    Paths(paths);
}
else if (args is ["bench", var baseline])
{
    // Use the very same driver with two builds in one process. Alternate
    // their order within each pair to reduce bias from changing CPU load.
    var context = new AssemblyLoadContext("baseline");
    foreach (string library in new[] { "Engine.Core.dll", "Engine.TwoD.dll" })
        context.LoadFromAssemblyPath(Path.GetFullPath(Path.Combine(baseline, library)));
    var assembly = context.LoadFromAssemblyPath(typeof(Scene).Assembly.Location);
    Func<int, Action<Vector2>> Baseline(string method) =>
        assembly.GetType(nameof(Scene))!.GetMethod(method)!.CreateDelegate<Func<int, Action<Vector2>>>();
    var old = Baseline(nameof(Scene.Batch));
    foreach (int count in new[] { 20, 1020, 3000, 6000 }) Measure(count, old(count), Scene.Batch(count));

    var burst = Baseline(nameof(Scene.Burst));
    foreach (int peak in new[] { 20, 10000, 50000 })
        Measure(peak, burst(peak), Scene.Burst(peak), burst: true);
}
else throw new ArgumentException("Expected compare PREFIX or bench BASELINE_DIRECTORY");

static int Bits(float x) => BitConverter.SingleToInt32Bits(x);
static string Point(Vector2 p) => $"{Bits(p.X)},{Bits(p.Y)}";

static void Queries(TextWriter output)
{
    Random rng = new(7309);
    foreach (float scale in new[] { .1f, 1, 10, 100, 1000, 3000 })
    foreach (float offset in new[] { 0, 1_000_000f })
    {
        World world = new();
        var space = Scene.Space(world);
        Vector2 Position() => new Vector2(offset, -offset) + scale * Delta(500);
        Vector2 Delta(float length) => new((rng.NextSingle() * 2 - 1) * length, (rng.NextSingle() * 2 - 1) * length);
        float Extent() => scale * (1 + rng.NextSingle() * 35);
        for (int i = 0; i < 700; i++)
        {
            string layer = i % 7 == 0 ? "actor" : "wall";
            world.Spawn($"e{i}").Add(i % 2 == 0
                ? new CollisionBody2D(Position(), layer, radius: Extent() / 2)
                : new CollisionBody2D(Position(), layer, size: new(Extent(), Extent())));
        }
        var buffer = new CollisionTarget2D[700];
        for (int i = 0; i < 5000; i++)
        {
            var p = Position();
            Vector2 d = (i / 5 % 6) switch
            {
                0 => Delta(900), 1 => Delta(1600) with { X = 0 }, 2 => Delta(1600) with { Y = 0 },
                3 => Delta(.0001f), 4 => Delta(1e7f), _ => Delta(80)
            };
            d *= scale;
            var size = new Vector2(Extent(), Extent());
            var layer = i % 3 == 0 ? "wall" : null;
            if (i % 5 < 3)
            {
                var hit = (i % 5) switch
                {
                    0 => space.Raycast(p, d, layer),
                    1 => space.CastBox(p, size, d, layer),
                    _ => space.CastCircle(p, size.X, d, layer)
                };
                output.WriteLine(hit is { } h
                    ? $"{h.Target} {Point(h.Point)} {Point(h.Normal)} {Bits(h.Fraction)}" : "-");
            }
            else
            {
                int count = i % 5 == 3 ? space.OverlapBox(p, size, buffer, layer)
                    : space.OverlapCircle(p, size.X, buffer, layer);
                output.Write(count);
                foreach (var target in buffer.AsSpan(0, count)) output.Write($" {target}");
                output.WriteLine();
            }
        }
    }
}

static void Paths(TextWriter output)
{
    Random rng = new(5483);
    for (int scene = 0; scene < 400; scene++)
    {
        World world = new();
        var space = Scene.Space(world);
        world.Spawn("a").Add(new CollisionBody2D(new(32), "actor", size: new(8)));
        for (int i = 0; i < 1525; i++)
        {
            var p = i < 25 ? new Vector2(rng.Next(512), rng.Next(512))
                : new Vector2(10000 + i % 50 * 16, 10000 + i / 50 * 16);
            world.Spawn($"w{i}").Add(new CollisionBody2D(p, "wall", size: new(4)));
        }
        PathWalk2D walk = default;
        var result = new Pathfinder2D(8, 8, 64).Find(space, "a", new(480), ref walk);
        output.Write($"{result} {walk.Status}");
        foreach (var p in walk.Remaining) output.Write($" {Point(p)}");
        output.WriteLine();
    }
}

static void Measure(int count, Action<Vector2> before, Action<Vector2> after, bool burst = false)
{
    Vector2[] directions = burst ? [new(60, 30), default]
        : [new(60, 30), new(200, 90), new(900, 700), new(3000, 0), new(0, 3000), default];
    foreach (var d in directions)
    {
        const int samples = 15;
        double[] a = new double[samples], b = new double[samples];
        int repeats = burst ? 3 : count == 20 || d.X == 60 || d == default ? 12 : 1;
        for (int i = -2; i < samples; i++)
        {
            double first = Time((i & 1) == 0 ? before : after);
            double second = Time((i & 1) == 0 ? after : before);
            if (i >= 0) (a[i], b[i]) = (i & 1) == 0 ? (first, second) : (second, first);
        }
        Array.Sort(a);
        Array.Sort(b);
        double left = a[samples / 2], right = b[samples / 2];
        if (burst) Console.Write("burst ");
        Console.WriteLine($"{count} {d.X} {d.Y} {left:F4} {right:F4} {right / left:F3}");

        double Time(Action<Vector2> batch)
        {
            long start = Stopwatch.GetTimestamp();
            for (int r = 0; r < repeats; r++) batch(d);
            return Stopwatch.GetElapsedTime(start).TotalMicroseconds / (Scene.Origins * repeats);
        }
    }
}

static class Scene
{
    public const int Origins = 128;
    public static CollisionSpace2D Space(World world) => CollisionSpace2D.Create(world,
        new CollisionLayer2D("actor", ["wall"], []), new CollisionLayer2D("wall", [], []));

    // Identical surviving bodies and rays, with and without an earlier crowd.
    public static Action<Vector2> Burst(int peak)
    {
        Random rng = new(627);
        Vector2 Position() => new(rng.NextSingle() * 8000, rng.NextSingle() * 8000);
        Vector2[] origins = Enumerable.Range(0, Origins).Select(_ => Position()).ToArray();
        World world = new();
        var space = CollisionSpace2D.Create(world, new CollisionLayer2D("body", ["body"], []));
        // Start with both edges on cell boundaries. As the actor moves,
        // some short sweeps cover more grid cells than there are survivors.
        var actor = new CollisionBody2D(new(44, 44), "body", radius: 4);
        world.Spawn("b0").Add(actor);
        for (int i = 1; i < peak; i++)
            world.Spawn($"b{i}").Add(new CollisionBody2D(Position(), "body", radius: 4));
        space.Raycast(default, new(60, 30));
        for (int i = peak - 1; i >= 20; i--) world.Remove($"b{i}");
        space.Raycast(default, new(60, 30));
        return d =>
        {
            foreach (var p in origins)
            {
                if (d != default) space.Raycast(p, d);
                else
                {
                    actor.Velocity = new(60, 30);
                    space.Move("b0", 1f / 60);
                }
            }
        };
    }

    public static Action<Vector2> Batch(int count)
    {
        Random rng = new(824);
        Vector2 PointInScene() => new(rng.NextSingle() * 2048, rng.NextSingle() * 1536);
        World world = new();
        var space = Space(world);
        var actor = new CollisionBody2D(new(32, 32), "actor", radius: 4);
        world.Spawn("a").Add(actor);
        for (int i = 1; i < count; i++)
            world.Spawn($"b{i}").Add(i <= (count == 20 ? 10 : 1000)
                ? new CollisionBody2D(PointInScene(), "wall", size: new(32))
                : new CollisionBody2D(PointInScene(), "actor", radius: 4));
        Vector2[] origins = Enumerable.Range(0, Origins).Select(_ => PointInScene()).ToArray();
        return d =>
        {
            if (d != default)
            {
                foreach (var p in origins) space.Raycast(p, d, "wall");
                return;
            }
            for (int i = 0; i < Origins; i++)
            {
                actor.Velocity = (i & 1) == 0 ? new(2, 1) : new(-2, -1);
                space.Move("a", 1);
            }
        };
    }
}
