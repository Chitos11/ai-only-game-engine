using System.Numerics;
using Engine.Cli;
using Engine.Core;
using Engine.Physics2D;
using Engine.Rendering;
using Engine.TwoD;

// Keep the required random stream and the two platform-sensitive observations independent.
if (args.Length == 0) return 2;
return args[0] switch
{
    "frame-cost" => MeasureFrame(),
    "random" => Run("random", seed => new RandomGame(seed), RandomGame.Register, seeded: true),
    "physics" => Run("physics", _ => new PhysicsGame(), PhysicsGame.Register),
    "camera" => Run("camera", _ => new CameraGame(), CameraGame.Register),
    _ => 2
};

static int MeasureFrame()
{
    var frame = new Frame2D();
    void Record()
    {
        frame.Begin(1920, 1080);
        for (int i = 0; i < 10000; ++i)
            frame.Sprite("atlas", new(0, 0, 8, 8), new(i % 1900, i % 1060, 16, 16));
        frame.End();
    }
    for (int i = 0; i < 20; ++i) Record();
    var times = new double[101];
    long allocated = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < times.Length; i++)
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        Record();
        times[i] = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
    Array.Sort(times);
    Console.WriteLine(GameJson.Write(new { sprites = frame.Count, iterations = times.Length,
        medianMs = times[times.Length/2], allocatedBytes = allocated }));
    return frame.Count == 10000 ? 0 : 1;
}

int Run<T>(string name, Func<long, T> create, Action<ComponentRegistry> register, bool seeded = false)
    where T : Simulation<int> => new GameCli<T, int>
{
    DefaultScene = $"{{\"probe\":\"{name}\"}}",
    RegisterComponents = register,
    Load = _ => create(0),
    LoadWithSeed = seeded ? (_, seed) => create(seed) : null,
    Inspect = (game, _) => new { game.Tick }
}.Run(args[1..]);

sealed class RandomGame : Simulation<int>
{
    private readonly Draw _draw = new();
    private readonly RandomStreams _streams;

    public static void Register(ComponentRegistry registry)
    {
        RandomStreams.Register(registry);
        registry.Register<Draw>("probe.draw");
    }

    public RandomGame(long seed) : base(60)
    {
        Register(Components);
        World.Spawn("roll").Add(_draw);
        _streams = new RandomStreams(seed);
        World.AddResource(_streams);
    }

    protected override void Update(int input)
    {
        _draw.Loot = _streams.GetStream("loot").NextInt(0, 100);
        _draw.Offset = _streams.GetStream("spawn").NextFloat();
    }

    private sealed class Draw
    {
        public int Loot { get; set; }
        public float Offset { get; set; }
    }
}

sealed class PhysicsGame : Simulation<int>
{
    private readonly PhysicsWorld2D _physics = new(new(0, 9.81f));
    private readonly Body2D _crate, _pendulum;
    private readonly MotionSample _sample = new();

    public static void Register(ComponentRegistry registry) => registry.Register<MotionSample>("probe.motion");

    public PhysicsGame() : base(60)
    {
        Register(Components);
        World.Spawn("bodies").Add(_sample);
        var floor = _physics.Create("floor", new(0, 6));
        floor.Box(new(30, 1)).Friction = .7f;
        _crate = _physics.Create("crate", new(-4, 1), Motion.Dynamic);
        _crate.Box(new(1.1f, .8f)).Friction = .6f;
        _crate.Rotation = .31f;
        _crate.Velocity = new(3.5f, 0);
        _pendulum = _physics.Create("pendulum", new(2, 3), Motion.Dynamic);
        _pendulum.Box(new(.6f, 1.4f)).Friction = .4f;
        _physics.Hinge(floor, _pendulum, new(1, 1));
        Observe();
    }

    protected override void Update(int input)
    {
        _physics.Step(DeltaSeconds);
        Observe();
        _sample.Collisions += _physics.Contacts.Count(c => c.Phase == ContactPhase.Enter);
    }

    private void Observe()
    {
        _sample.Crate = _crate.Position;
        _sample.Velocity = _crate.Velocity;
        _sample.Rotation = _crate.Rotation;
        _sample.Pendulum = _pendulum.Position;
        _sample.Angle = _pendulum.Rotation;
    }

    private sealed class MotionSample
    {
        public Vector2 Crate { get; set; }
        public Vector2 Velocity { get; set; }
        public float Rotation { get; set; }
        public Vector2 Pendulum { get; set; }
        public float Angle { get; set; }
        public int Collisions { get; set; }
    }
}

sealed class CameraGame : Simulation<int>
{
    private readonly Camera2D _camera = new(new(320, 180));
    private readonly ViewSample _sample = new();

    public static void Register(ComponentRegistry registry) => registry.Register<ViewSample>("probe.view");

    public CameraGame() : base(60)
    {
        Register(Components);
        _sample.Center = _camera.Center;
        World.Spawn("camera").Add(_sample);
    }

    protected override void Update(int input)
    {
        var target = new Vector2((Tick * 7) % 1200, (Tick * 13) % 800);
        _camera.FollowSmooth(target, new(0, 0, 1200, 800), DeltaSeconds, .025f + (Tick % 120) * .001f);
        _sample.Center = _camera.Center;
        _sample.Screen = _camera.Project(target);
    }

    private sealed class ViewSample
    {
        public Vector2 Center { get; set; }
        public Vector2 Screen { get; set; }
    }
}
