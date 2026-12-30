# Deterministic parallel reads

A game can split independent queries across workers. The engine creates no
workers for these calls and has no job API. Keep the serial version as the
reference. The same inputs must yield the same state hash at every tick.

## What can run together?

| Operation | Concurrent calls on the same space |
| --- | --- |
| 2D and 3D `Raycast`, `CastBox`, `OverlapBox` | Yes. Give each call its own output buffer. |
| 2D `CastCircle`, `OverlapCircle` and 3D `CastSphere`, `OverlapSphere` | Yes, including the first read after adding, replacing or removing bodies. No preparation call is needed. |
| `Pathfinder2D.Find` | Yes, with **one finder per worker** and **one `PathWalk2D` per actor**. Never share a finder or copies of a walk. Budget for one search grid per worker. |
| `Follow`, `Move`, `Teleport`, `StepContacts`, contact handling | Run on the single writer. Even `Follow` changes velocity. |
| Other engine operations, including `Engine.Physics2D` queries | No concurrent access guarantee here. |

While readers run, **do not change the world, its bodies or its collision
spaces**. This includes layer edits, tile registration, loading and restoring.
Join all readers before resuming writes. The engine does not enforce this
boundary. Scratch storage belongs to each space and thread. Use accumulated
diagnostic counts after the join, never to decide a game outcome.

## Rules for repeatable ticks

1. Separate read phases from write phases. Workers only read inputs, including
   world and collision state. Only one thread commits changes.
2. Number jobs in entity creation order, write to the corresponding result
   slot and apply in that order. Never concatenate per-thread lists or use
   completion order, thread IDs or worker count to decide results.
3. Never draw random numbers in parallel. Preserve the serial **condition,
   stream, API, arguments and call order**. Draw unconditional inputs before
   dispatch in their original order. For conditional draws, join the readers,
   draw in order, then continue computing. Keep inseparable work serial.
   Drawing unused values shifts later results. Separate streams per actor
   would change existing replays. Do not skip raw words to guess a stream
   position. `NextInt` may reject a word and consume more.
4. Resolve ties with a total order, for example score followed by a unique
   entity creation order or tile index.
5. Sum floating-point values on one thread in job order. Per-worker partial
   sums change rounding as the worker count changes.
6. Keep worker count out of state, snapshots and recordings. With one worker,
   run the same jobs directly in order without starting another thread.
7. Finish every job, then report the error from the lowest failing job
   number. Limit work by deterministic counts, such as nodes visited in a
   search. Never stop a simulation operation on a wall-clock timeout.

## Sight checks in a fresh starter

From the engine root with .NET 10, generate a project in an unused directory.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name Lookouts --out ../Lookouts
cd ../Lookouts
```

Remove `Program.Windows.cs` from this new project and replace `Program.cs`
with the following. Twenty guards look toward the same moving target. The
wall sometimes hides it from every guard. Only guards with a clear view roll
a new value. The example allocates input and result arrays for clarity. In
a hot loop, reuse buffers when the number of jobs stays the same.

```csharp
using System.Numerics;
using Engine.Core;
using Engine.TwoD;

int workers = int.Parse(args[0]);
var game = new LookoutGame(workers);
for (int i = 0; i < 100; i++)
{
    game.Step(i % 2 == 0 ? 0 : 64);
    Console.WriteLine($"{game.Tick} {game.Draws} {game.StateHash()}");
}

sealed class Guard
{
    public int Y { get; init; }
    public int Roll { get; set; }
}

sealed class LookoutGame : Simulation<int>
{
    readonly int workers;
    public int Draws { get; private set; }

    public LookoutGame(int workers) : base(60)
    {
        this.workers = workers;
        Components.Register<Guard>("lookout.guard");
        CollisionSpace2D.Register(Components);
        RandomStreams.Register(Components);
        World.AddResource(new RandomStreams(42));
        CollisionSpace2D.Create(World, new CollisionLayer2D("wall", [], []));
        World.Spawn("wall").Add(new CollisionBody2D(new(50, 0), "wall", size: new(4, 100)));
        for (int i = 0; i < 20; i++)
            World.Spawn($"g{i}").Add(new Guard { Y = 4 * i });
    }

    protected override void Update(int targetY)
    {
        var space = CollisionSpace2D.For(World);
        var guards = World.Read<Guard>().ToArray();
        var visible = new bool[guards.Length];
        var errors = new Exception?[guards.Length];
        void Look(int i)
        {
            try
            {
                Vector2 eye = new(0, guards[i].Y);
                visible[i] = space.Raycast(eye, new Vector2(100, targetY) - eye, "wall") == null;
            }
            catch (Exception error) { errors[i] = error; }
        }

        if (workers == 1)
            for (int i = 0; i < guards.Length; i++) Look(i);
        else
            Parallel.For(0, guards.Length, new ParallelOptions { MaxDegreeOfParallelism = workers }, Look);

        foreach (var error in errors)
            if (error != null) throw error;
        var rng = World.GetResource<RandomStreams>().GetStream("sight");
        Draws = 0;
        for (int i = 0; i < guards.Length; i++)
        {
            if (!visible[i]) continue;
            guards[i].Roll = rng.NextInt(0, 1_073_741_825);
            Draws++;
        }
    }
}
```

Run `dotnet run -c Release -p:EngineHeadless=true -- 1` and repeat with 2, 4
and 8. Each line gives the tick, the number of random calls and the state
hash, including stream state. All four runs should match line for line.
`MaxDegreeOfParallelism` caps concurrency. The runtime schedules the work.

## When to stay serial

These twenty rays illustrate ordering. Small batches can take longer with
workers. In a four-core Linux VM, a compute-only prototype with four workers
spent 1–2 µs at the median and 14–40 µs at the 99th percentile on dispatch
and joining. These measurements describe the prototype. Measure your own
game and scheduler, including the slowest frames.

| Serial median | Four-worker median | Serial p99 | Four-worker p99 |
| ---: | ---: | ---: | ---: |
| 12 µs | 5 µs | 28 µs | 46 µs |
| 49 µs | 15 µs | 71 µs | 60 µs |
| 98 µs | 27 µs | 123 µs | 84 µs |
| 402 µs | 100 µs | 423 µs | 179 µs |

Below about 25 µs the tail could get worse. Batches around 100 µs or more
showed a clearer benefit on that machine.
