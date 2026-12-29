# Top-down pathfinding

A guard patrols the left side of a yard. It sees the player through the upper
door, follows when that door shuts, and uses the lower passage instead. Close
both doors to see where the route ends. After losing sight for 12 ticks, the
guard returns to its patrol.

From the repository root, generate a starter with the .NET 10 SDK. Keep its
libraries and project. Replace the entry point and level, and add the replay.
Use the headless target on either OS.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name Yard --out ../Yard
cd ../Yard
```

### `Program.cs`
```csharp
using System.Numerics;
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;

return new GameCli<Yard, Input>
{
    DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
    Load = file => new Yard(File.ReadAllText(file)),
    RegisterComponents = Yard.Register,
    Collision = CollisionQuery2D.Read<Input>,
    Pathfinding = (g, options) => PathQuery2D.Read(g, options, g.Paths,
        e => e.Has<Guard>() ? e.Get<Guard>().Walk : default),
    Inspect = (game, _) => game.State()
}.RunApp(args);

readonly record struct Input(bool Hide = false, bool Upper = false, bool Lower = false, int Right = 0);

sealed class Guard
{
    public StateValue Mode;
    public TickTimer Memory;
    public PathWalk2D Walk;
    public Vector2 LastSeen;
    public bool GoingDown = true;
    public int Searches;
    public int Interruptions;
}

sealed class Yard : Simulation<Input>
{
    static readonly TileMap2D Map = new(["...#...", ".......", "...#...", ".......", "...#..."], 10);
    static readonly StateRules Rules = new("Patrol",
        StateRule.On("Patrol", "seen", "Chase"), StateRule.On("Chase", "lost", "Patrol"));
    public readonly Pathfinder2D Paths = new(Map, diagonals: false);

    public static void Register(ComponentRegistry registry)
    {
        CollisionSpace2D.Register(registry);
        registry.Register<Guard>("yard.guard", runtimeOnly: true);
    }

    public Yard(string scene) : base(10)
    {
        Register(Components);
        LoadScene(scene);
        World.Find("guard").Add(new Guard { Mode = Rules.Start(0) });
        RegisterWalls();
    }

    void RegisterWalls() => CollisionSpace2D.For(World).RegisterTiles("wall", Map.Solids);
    protected override void OnRestored() => RegisterWalls();
    CollisionBody2D Body(string id) => World.Find(id).Get<CollisionBody2D>();

    protected override void Update(Input input)
    {
        long now = Tick + 1;
        var space = CollisionSpace2D.For(World);
        var guard = World.Find("guard").Get<Guard>();
        var upper = Body("upper");
        var lower = Body("lower");
        bool changed = upper.Enabled != input.Upper || lower.Enabled != input.Lower;
        upper.Enabled = input.Upper;
        lower.Enabled = input.Lower;

        var hero = Body("hero");
        hero.Velocity = new(input.Right * TickRate, 0);
        space.Move("hero", DeltaSeconds);
        var here = Body("guard").Center;
        var delta = hero.Center - here;
        bool seen = !input.Hide && space.Raycast(here, delta, "wall") == null
                                && space.Raycast(here, delta, "door") == null;
        if (seen)
        {
            guard.LastSeen = hero.Center;
            guard.Memory.Start(now, 12);
        }
        string? signal = seen ? "seen" : guard.Memory.IsFinished(now) ? "lost" : null;
        var transition = Rules.Step(ref guard.Mode, now, signal);
        if (here == new Vector2(15, 15)) guard.GoingDown = true;
        if (here == new Vector2(15, 35)) guard.GoingDown = false;
        Vector2 goal = guard.Mode.Current == "Chase" ? guard.LastSeen : new(15, guard.GoingDown ? 35 : 15);
        var status = guard.Walk.Status;
        if (status == WalkStatus2D.Idle || transition.Changed || !Paths.SameCell(guard.Walk.Goal, goal)
            || status == WalkStatus2D.Blocked && changed)
            Search();

        if (space.Follow("guard", ref guard.Walk, 100, DeltaSeconds) == WalkStatus2D.Blocked &&
            guard.Walk.Reason == PathFailure2D.Obstructed)
        {
            guard.Interruptions++;
            Search();
            space.Follow("guard", ref guard.Walk, 100, DeltaSeconds);
        }
        space.Move("guard", DeltaSeconds);

        void Search()
        {
            guard.Searches++;
            Paths.Find(space, "guard", goal, ref guard.Walk);
        }
    }

    public object State()
    {
        var guard = World.Find("guard").Get<Guard>();
        var p = Body("guard").Center;
        return new { p.X, p.Y, guard.Mode.Current, guard.Searches, guard.Interruptions,
                     guard.Walk.Status, guard.Walk.Reason };
    }
}
```

### `data/level.json`
```json
{
  "format": 1,
  "resources": {
    "engine.layers": {
      "layers": [
        {"name":"guard","blocks":["wall","door"],"touches":[]},
        {"name":"hero","blocks":["wall","door"],"touches":[]},
        {"name":"door","blocks":[],"touches":[]},
        {"name":"wall","blocks":[],"touches":[],"tiles":true}
      ]
    }
  },
  "entities": [
    {"id":"guard","components":{"engine.collision":{"center":{"x":15,"y":15},"layer":"guard","radius":4}}},
    {"id":"hero","components":{"engine.collision":{"center":{"x":55,"y":15},"layer":"hero","radius":3}}},
    {"id":"upper","components":{"engine.collision":{"center":{"x":35,"y":15},"layer":"door","size":{"x":10,"y":10},"enabled":false}}},
    {"id":"lower","components":{"engine.collision":{"center":{"x":35,"y":35},"layer":"door","size":{"x":10,"y":10},"enabled":false}}}
  ]
}
```

### `data/chase.json`
```json
[
  {"ticks":4,"input":{"hide":true}},
  {"ticks":1,"input":{}},
  {"ticks":2,"input":{"upper":true}},
  {"ticks":2,"input":{"upper":true,"lower":true}},
  {"ticks":5,"input":{"upper":true}},
  {"ticks":1,"input":{"upper":true,"right":1}},
  {"ticks":1,"input":{"upper":true,"right":10}},
  {"ticks":24,"input":{"upper":true,"hide":true}}
]
```

## Inspect a choice

```sh
dotnet run -p:EngineHeadless=true -- run --replay data/chase.json
dotnet run -p:EngineHeadless=true -- path --entity guard --goal 55,15 --replay data/chase.json --ticks 6 --limit 2
dotnet run -p:EngineHeadless=true -- path --entity guard --goal 55,15 --replay data/chase.json --ticks 8
dotnet run -p:EngineHeadless=true -- path --entity guard --goal 35,15 --replay data/chase.json --ticks 8
dotnet run -p:EngineHeadless=true -- inspect --entity guard --replay data/chase.json --ticks 15
```

At tick 6, compare the new `path` from the current center with the saved
`walk.remaining`. The latter includes the waypoint just reached until the next
`Follow` observes it. At tick 8, `unreachable` means both passages are shut.
Asking for the upper door itself gives `goalBlocked` with `blocker.entity`
equal to `upper`. Opening the lower door at tick 10 lets the guard resume.
At tick 15 the player moves one unit in the same cell. At tick 16 it changes
cells. Compare `yard.guard.searches` at ticks 14, 15 and 16.

`path` is opt-in. Pass world coordinates as `--goal x,y`. Use `--max-visited N`
to cap the search and `--ignore layer,layer` to omit temporary obstacles
from planning. Each page has `items`, `total`, `remaining` and `next`. Append
the returned `--from N --limit N` to the same query. Both pages use the same
range, starting at zero with up to 100 items by default. A valid query that
finds no path returns `ok: true` and `found: false`. For a standalone
`PathWalk2D` component the optional saved-walk callback can be omitted.

## Movement and cost

- Use one `Pathfinder2D` per grid for sequential searches. Give it a tile map
  or supply columns, rows, cell size and the top-left origin. The grid bounds
  apply to the center, including the left and top but excluding the right and
  bottom. The grid supports up to 4,194,304 cells with distinct float centers.
  Register tiles separately in the collision space, including after restore.
- `Find` uses the mover's size or radius and its one-way `blocks` mask. A
  disabled mover passes through walls as in `Move`. Each enabled obstacle is
  checked along the whole edge. Boxes may slide against walls and circles
  retain their round edges. Diagonals require the whole rectangle swept by
  the center to be clear for the body, including both orthogonal neighbors.
  This conservatively admits every possible X-first staircase at any speed.
- The goal is the center of its cell. A displaced start first returns to its
  own center, X then Y, or Y then X if needed. Those alignment steps are free.
  In the same cell the cost is zero, with only alignment left to walk.
  A* charges 10 per orthogonal step and 14 per diagonal (enabled by default).
  The queue compares total estimated cost, then remaining estimate, then row
  and column. Neighbors are tried in row order, keeping the first equal-cost
  parent. Blocker ties prefer tile index then ordinal entity ID.
- `Visited` counts settled cells, including start and goal. `startBlocked`
  means the body overlaps something or cannot align safely. `outside` covers
  either endpoint. An invalid start has no closest cell. With `goalBlocked`,
  `outside` at the goal, or `unreachable`, the walk stops with a route to the
  reachable cell nearest the goal cell by squared grid distance, then row
  and column. `Cost` is the cost to that cell. On `limit`, only settled cells
  compete. `Truncated` also flags a partial search if a blocked or outside
  goal was already known. Call `walk.TakeClosest()` to walk a nonempty
  fallback, or leave the actor stopped. The original search reason stays visible.
- Give each actor its own default `PathWalk2D` field. Pass writable storage
  by `ref`, using `World.ForEach` for struct components. Copies of a started
  walk share storage. Read `Remaining` before the next mutation. The world
  saves the route, cursor, original goal and stop reason. The search queue
  and collision index are transient. The search and walk reuse buffers up
  to their warmed capacities. The rules need only Engine.Core and Engine.TwoD.
- Call `Follow` with positive world units per second and a positive tick
  duration. It sets velocity toward at most one waypoint per tick. Use the
  same duration in `Move`. A new obstruction stops the walk before an unsafe
  step, including bodies ignored only during planning. The game chooses
  whether to plan again. To spread work over eight ticks, test
  `(Tick & 7) == (entity.Order & 7)` before comparing cells and searching.
  Both values survive snapshots. Keep following the old path until that slot.
