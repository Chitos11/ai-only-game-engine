# Top-down collision and line of sight

See [deterministic parallel reads](parallel.md) to run sight checks together before moving actors.

In this headless game, the hero touches a pickup, slides past a wall, then
walks into the guard's circular reach. A ray from the guard tests visibility.
Start from the engine root with the .NET 10 SDK and a fresh output directory.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name Lookout --out ../Lookout
cd ../Lookout
```

Replace the entry point and level, then add the replay and checks below.
Keep the other files. Use the headless target to exclude the old Windows view.

### `Program.cs`
```csharp
using Engine.Cli;
using Engine.Core;
using Engine.TwoD;
using System.Numerics;

return new GameCli<Lookout, Walk>
{
    DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
    Load = file => new Lookout(File.ReadAllText(file)),
    LoadSceneText = (json, _) => new Lookout(json),
    RegisterComponents = CollisionSpace2D.Register,
    Collision = CollisionQuery2D.Read<Walk>,
    Inspect = (game, _) => game.State()
}.RunApp(args);

readonly record struct Walk(float X, float Y);

sealed class Lookout : Simulation<Walk>
{
    public Lookout(string scene) : base(64)
    {
        CollisionSpace2D.Register(Components);
        LoadScene(scene);
    }

    CollisionBody2D Body(string id) => World.Find(id).Get<CollisionBody2D>();

    protected override void Update(Walk input)
    {
        var space = CollisionSpace2D.For(World);
        Body("hero").Velocity = new Vector2(input.X, input.Y);
        space.Move("hero", DeltaSeconds);
        space.StepContacts(Tick + 1);
    }

    public object State()
    {
        var space = CollisionSpace2D.For(World);
        var hero = Body("hero").Center;
        var guard = Body("guard").Center;
        bool pickup = false;
        foreach (var e in space.Events)
            if (e.Phase == TouchPhase2D.Enter && (e.A.Entity == "coin" || e.B.Entity == "coin"))
                pickup = true;
        return new
        {
            hero.X, hero.Y, pickup,
            blocked = space.LastMove("hero")?.Blocked ?? Contact2D.None,
            visible = space.Raycast(guard, hero - guard, "wall") == null
        };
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
        {"name":"hero","blocks":["wall","enemy"],"touches":["item","wall","enemy"]},
        {"name":"item","blocks":[],"touches":[]},
        {"name":"wall","blocks":[],"touches":[]},
        {"name":"enemy","blocks":[],"touches":[]}
      ]
    }
  },
  "entities": [
    {"id":"hero","components":{"engine.collision":{"center":{"x":0,"y":0},"layer":"hero","radius":1}}},
    {"id":"coin","components":{"engine.collision":{"center":{"x":3,"y":0},"layer":"item","radius":1}}},
    {"id":"brick","components":{"engine.collision":{"center":{"x":8,"y":0},"layer":"wall","size":{"x":2,"y":4}}}},
    {"id":"guard","components":{"engine.collision":{"center":{"x":12,"y":0},"layer":"enemy","radius":2}}}
  ]
}
```

### `data/walk.json`
```json
[
  {"ticks":3,"input":{"x":128,"y":0}},
  {"ticks":2,"input":{"x":0,"y":192}},
  {"ticks":1,"input":{"x":320,"y":-320}}
]
```

### `data/lookout.json`
```json
[
  {"tick":1,"expect":{"x":2,"pickup":true,"visible":false}},
  {"tick":2,"expect":{"x":4,"pickup":false}},
  {"tick":3,"expect":{"x":6,"blocked":"right","visible":false}},
  {"tick":5,"expect":{"y":6,"visible":true}},
  {"tick":6,"expect":{"x":11,"blocked":"up","visible":true}}
]
```

## Run it

```sh
dotnet build -c Release -p:EngineHeadless=true
dotnet bin/Release/net10.0/Lookout.dll validate
dotnet bin/Release/net10.0/Lookout.dll run --replay data/walk.json
dotnet bin/Release/net10.0/Lookout.dll verify --checks data/lookout.json --replay data/walk.json
dotnet bin/Release/net10.0/Lookout.dll collision --entity hero --replay data/walk.json --ticks 1
dotnet bin/Release/net10.0/Lookout.dll collision --entity hero --replay data/walk.json --ticks 3
dotnet bin/Release/net10.0/Lookout.dll collision --ray 4,1,10,0 --layer item --exclude hero --replay data/walk.json --ticks 3
dotnet bin/Release/net10.0/Lookout.dll trace --replay data/walk.json --out walk.jsonl
```

At tick 1 the coin appears in both `contacts.items` and `overlaps.items`.
At tick 3, `move.horizontal.entity` is `brick`. The wall touches the hero
without overlapping. The last ray goes from (4, 1) to (14, 1). It misses the
item layer and identifies `brick` under `excluded.target` with `reason` set to
`layer`. The entity query accepts `--layer NAME` and pages both lists with
`--from 0 --limit 100` by default. Either query also takes `--scene FILE`,
`--start-scene NAME` for [scene lists](scenes.md), and `--data DIR`.
Omit the `Collision` hook in games that do not offer this command.

## Use in a simulation

* Declare up to 32 case-sensitive layer names. Each body has a center and
  exactly one positive full `size` or `radius`. The optional `velocity`
  defaults to zero and `enabled` to true. Disabled bodies can move freely
  and are absent from searches and contacts. Keep layer definitions fixed
  for the life of the world. In code-only worlds, use `CollisionSpace2D.Create`
  with `CollisionLayer2D` rules instead of loading a scene.
* `Move(id, seconds)` sweeps X then Y. Only the moving layer's `blocks`
  matters. Each blocked axis loses its velocity. Check `Horizontal` and
  `Vertical` for the blocker. An initially overlapping blocker sets
  `StartedOverlapping` and is ignored for this move. If the exact stopping
  position falls between floats, the body stops on the free side. This
  counts as contact and allows sliding across flat seams without overlap.
  Move bodies in a stable order. Each sees the positions left by earlier
  moves. Use `Teleport` to set a center directly. It clears that body's
  last move.
* After moving, call `StepContacts(Tick + 1)` once. Either layer's `touches`
  opts a pair in. The `Events` span reports enter, stay and exit, including
  contact at a boundary. Read it before the next step. The runtime resource
  `engine.contacts` preserves pair history and last moves across snapshots.
  Always get the space for the current `World` after restoring or changing scenes.
* For tile walls add `"tiles":true` to the wall rule and call
  `CollisionSpace2D.For(World).RegisterTiles("wall", map.Solids)` after
  `LoadScene` and again in `OnRestored()` using the restored map. Register
  one group per marked layer in declaration order before using the space.
  The engine checks for missing groups. Tile indices start at zero across
  all groups. Tiles win ties before entities in spawn order.
* `Raycast(origin, delta)`, `CastBox(center, size, delta)` and
  `CastCircle(center, radius, delta)` test a segment and give the closest
  target, point, outward normal and fraction in [0, 1]. Starting inside
  returns fraction zero, the starting center and a zero normal. A stationary
  cast tests only the interior. Box and circle casts ignore paths that
  merely graze a surface. Moving into a surface from its boundary gives
  fraction zero and the surface normal. A ray starting on a box face
  misses that box when it points away or travels along the face. At a
  corner it can still enter the other face at fraction zero. A ray from
  outside counts a grazing hit so a line of sight cannot pass through a
  seam between walls.
  `OverlapBox` and `OverlapCircle` take a
  `Span<CollisionTarget2D>` in place of the delta and require strict
  overlap. They write what fits and return the total count. All five calls
  accept optional `layer` and `exclude` (entity ID). Reuse the buffer for
  allocation-free queries after the index and scratch lists have warmed up.
* Each shape occupies one grid cell at a scale chosen from its longest
  side or diameter. Spawning, removing or replacing a body updates its
  own entry. Queries still return tiles first and entities in spawn order.
  `NarrowPhaseTests` counts detailed shape tests and `GridInsertions` counts
  entries into cells, including moves between cells. Both counters start
  fresh after a restore and have no effect on the state hash.

## Choosing gaps and steps

Keep a deliberate gap or step larger than the contact tolerance. Near the
origin, a step of 0.001 blocks a sliding box or circle. Gaps and steps
smaller than 0.0001 may be indistinguishable from contact. Allow more room
at large coordinates.

Use the axis separating the two shapes. Each shape contributes a rounding
bound in world units.

* For a body or a query shape use
  `(abs(center) + extent) / 8388608 + float.Epsilon`. The extent is half
  the box size on this axis or the radius of the circle.
* For a terrain rectangle use
  `(abs(origin) + length) / 8388608 + float.Epsilon`. Here `origin` is
  `Rect2D.X` or `Rect2D.Y`. The bound includes the full width or height
  because the far edge is computed from the stored corner plus the length.

For flat contact the tolerance is `roundoffA + roundoffB + 2/32768`, as in
[3D](collision-3d.md). A body can slide along a floor without being shifted
toward the opposite wall. A circle moving along a flat face can reach the
next tile with its leading arc before the center crosses the seam. Pushing
into an isolated corner at an angle still stops at the arc. Curved distances
and rays use only rounding uncertainty. A gap that a body treats as contact
can still admit a ray.

For example, an 8-pixel-high player centered at Y = 476 rests on a floor
entity centered at Y = 980 with height 1000. Both faces meet at Y = 480.
The tolerance is about `(476 + 4 + 980 + 500) / 8388608 + 2/32768`, or
0.000295 pixels. A step of 0.001 pixels here is large enough to block the
player. A terrain tile starting at Y = 480 with height 1000 contributes
the same rounding bound as this floor entity.

The walking tests cover cell sizes 0.3–3 with slab thicknesses up to 100,
and 10–96 pixels with thicknesses up to 1000 pixels. For thicker floors,
use `RegisterTiles` and give adjacent rectangles the same top coordinate.
Very thick entities can round to different heights at their shared edge
even if the intended tops match.
