# 3D collision and screen picking

For concurrent casts and overlaps, see [deterministic parallel reads](parallel.md).

Build a dock where a runner jumps onto a raised platform, picks up a coin and
stops at a closed door. A guard can see the runner when the door opens.
Start in the repository root with .NET 10 and choose an unused folder.

```sh
dotnet run --project src/Engine.Tool -- new --template skyway --name Dock --out ../Dock
cd ../Dock
```

Replace the entry point and level, then add the replay. Keep the rest of the
generated files. Use `-p:EngineHeadless=true` on both systems to exclude the
old Windows view. The example uses the portable offscreen renderer.

### `Program.cs`
```csharp
using Engine.Cli;
using Engine.Core;
using Engine.Gpu;
using Engine.ThreeD;
using System.Drawing;
using System.Numerics;

return new GameCli<Dock, Walk>
{
    DefaultScene = Path.Combine(AppContext.BaseDirectory, "data", "level.json"),
    Load = file => new Dock(File.ReadAllText(file)),
    LoadSceneText = (json, _) => new Dock(json),
    RegisterComponents = CollisionSpace3D.Register,
    Collision = CollisionQuery3D.Read<Walk>,
    Inspect = (game, _) => game.State(),
    DrawFrame = (_, frame) =>
    {
        frame.Begin(960, 540);
        var screen = new RectangleF(0, 0, 960, 540);
        frame.Sprite("dock", screen, screen);
    },
    Render = Offscreen.Command<Dock>((device, game) => device.RegisterScene("dock", 960, 540, game.Draw))
}.RunApp(args);

readonly record struct Walk(float X, bool Jump, bool Open);

sealed class Dock : Simulation<Walk>
{
    static readonly Box3D[] Ground = [
        new(new(0, -.5f, 0), new(10, 1, 4)),
        new(new(1, .5f, 0), new(5, 1, 3))
    ];
    static readonly Camera3D Camera = new(new(3.75f, 5.8f, 11), new(2, 2.25f, 0), Vector3.UnitY);
    CollisionSpace3D Space => CollisionSpace3D.For(World);
    CollisionBody3D Body(string id) => World.Find(id).Get<CollisionBody3D>();

    public Dock(string scene) : base(8)
    {
        CollisionSpace3D.Register(Components);
        LoadScene(scene);
        Space.RegisterTiles("wall", Ground);
    }

    protected override void OnRestored() => Space.RegisterTiles("wall", Ground);

    protected override void Update(Walk input)
    {
        var hero = Body("hero");
        Body("door").Enabled = !input.Open;
        bool grounded = Space.LastMove("hero")?.Blocked.HasFlag(Contact3D.Down) == true;
        float vy = grounded && input.Jump ? 6 : hero.Velocity.Y - 1;
        hero.Velocity = new(input.X, vy, 0);
        Space.Move("hero", DeltaSeconds);
        Space.StepContacts(Tick + 1);
        foreach (var e in Space.Events)
            if (e.Phase == TouchPhase3D.Enter && (e.A.Entity == "coin" || e.B.Entity == "coin"))
                Body("coin").Enabled = false;
    }

    public object State()
    {
        var hero = Body("hero").Center;
        var guard = Body("guard").Center;
        var sight = Space.Raycast(guard, hero - guard, "wall");
        var (eye, direction) = Camera.ScreenRay(new(480, 270), 960, 540);
        var pick = Space.Raycast(eye, direction * Camera.Far);
        return new
        {
            hero.X, hero.Y, collected = !Body("coin").Enabled,
            grounded = Space.LastMove("hero")?.Blocked.HasFlag(Contact3D.Down) == true,
            visible = sight == null, occluder = sight?.Target.Entity, pointedAt = pick?.Target.Entity
        };
    }

    public void Draw(IRenderer3D view)
    {
        view.Begin(Camera, 0x243D70, 0xBEE6F1);
        void DrawAt(Mesh3D mesh, Vector3 center, Vector3 size, int color) =>
            view.Draw(mesh, Matrix4x4.CreateScale(size) * Matrix4x4.CreateTranslation(center), color);
        foreach (var box in Ground) DrawAt(Mesh3D.Box, box.Center, box.Size, 0x5879A0);
        foreach (var e in World.Entities)
        {
            var b = e.Get<CollisionBody3D>();
            if (!b.Enabled) continue;
            int color = e.Id switch { "hero" => 0x42FFCE, "door" => 0xE17A51, "coin" => 0xFFCB31, _ => 0xBA8FFF };
            DrawAt(b.Size.HasValue ? Mesh3D.Box : Mesh3D.Diamond, b.Center,
                b.Size ?? new Vector3(2 * b.Radius!.Value), color);
        }
    }
}
```

### `data/level.json`
```json
{
  "format": 1,
  "resources": {
    "engine.layers3d": { "layers": [
      { "name": "hero", "blocks": ["wall"], "touches": ["wall", "item"] },
      { "name": "wall", "blocks": [], "touches": [], "tiles": true },
      { "name": "item", "blocks": [], "touches": [] },
      { "name": "guard", "blocks": [], "touches": [] }
    ] }
  },
  "entities": [
    { "id": "hero", "components": { "engine.collision3d": {
      "layer": "hero", "center": { "x": -3.5, "y": 0.5, "z": 0 }, "size": { "x": 1, "y": 1, "z": 1 }
    } } },
    { "id": "door", "components": { "engine.collision3d": {
      "layer": "wall", "center": { "x": 2, "y": 2.5, "z": 0 }, "size": { "x": 0.5, "y": 3, "z": 3 }
    } } },
    { "id": "coin", "components": { "engine.collision3d": {
      "layer": "item", "center": { "x": 0.25, "y": 1.5, "z": 0 }, "radius": 0.25
    } } },
    { "id": "guard", "components": { "engine.collision3d": {
      "layer": "guard", "center": { "x": 3, "y": 1.5, "z": 0 }, "size": { "x": 0.75, "y": 1, "z": 0.75 }
    } } }
  ]
}
```

### `data/jump.json`
```json
[
  { "ticks": 1, "input": {} },
  { "ticks": 1, "input": { "x": 2, "jump": true } },
  { "ticks": 20, "input": { "x": 2 } },
  { "ticks": 4, "input": { "x": 2, "open": true } }
]
```

## Inspect the replay

```sh
dotnet run -p:EngineHeadless=true -- validate
dotnet run -p:EngineHeadless=true -- run --replay data/jump.json --ticks 13
dotnet run -p:EngineHeadless=true -- collision --replay data/jump.json --ticks 22 --entity hero
dotnet run -p:EngineHeadless=true -- collision --replay data/jump.json --ticks 22 --ray 3,1.5,0,-3,0,0 --exclude guard --layer item
dotnet run -p:EngineHeadless=true -- collision --replay data/jump.json --ticks 26 --ray 3,1.5,0,-3,0,0 --exclude guard
dotnet run -p:EngineHeadless=true -- render --replay data/jump.json --ticks 7 --out jump.png
dotnet run -p:EngineHeadless=true -- trace --replay data/jump.json --out dock.jsonl
dotnet run -p:EngineHeadless=true -- diff --before dock.jsonl --replay data/jump.json
```

| Tick | What to check |
| --- | --- |
| 1 | Gravity produces the first `Down` contact, allowing a jump on the next tick. |
| 7 | The runner is airborne at Y = 3.125. The yellow coin is still visible. |
| 13 | The runner lands on tile 1 at Y = 1.5. Entering the coin disables it. |
| 22 | `move.horizontal.entity` is `door`, `move.vertical.tile` is 1, and `overlaps.total` is 0. The screen center points at the door. |
| 26 | The disabled door lets the runner reach X = 2.25. The guard's ray reaches the runner. |

`contacts` uses the current shape and touch rules. `overlaps` lists strict
penetrations. Page either result with `--from 0 --limit 1`. An entity query
also returns the body and last movement. These read-only queries leave the
next contact transition intact. For a ray, the last three numbers give the
displacement. At tick 22 the item filter misses. The reply explains this with
`reason` set to `layer` and the nearest excluded target in `excluded`.
Use `--exclude` to ignore the shooter. Omit `--layer` to search all layers.

## Port a 2D game

| [2D](collision-2d.md) | 3D |
| --- | --- |
| `Engine.TwoD`, `CollisionSpace2D` | `Engine.ThreeD`, `CollisionSpace3D` |
| `engine.collision`, `engine.layers`, `engine.contacts` | `engine.collision3d`, `engine.layers3d`, `engine.contacts3d` |
| `Vector2`, rectangle or disk | `Vector3`, axis-aligned box or sphere |
| `RegisterTiles` takes rectangles | `RegisterTiles` takes `Box3D` values with centers and full sizes |
| X then Y, positive Y down | X then Y then Z, negative Y down, positive Z front. `Depth` identifies the Z blocker. |
| `CastCircle`, `OverlapCircle` | `CastSphere`, `OverlapSphere` |
| `--ray x,y,dx,dy` | `--ray x,y,z,dx,dy,dz` |
| A ray starting on a box face hits at fraction zero only when it enters a face, returning that face's normal. | A ray starting on the surface hits at fraction zero in any direction, with a zero normal. |

Register each space once with the component registry. Load its layer resource
from a scene or use `CollisionSpace3D.Create(world, layers)` for a new
programmatic world. Both spaces can share one world. Retrieve each with
`For(World)` after a scene change or restore. The rules, bodies and contact
history are saved. Re-register the same immutable boxes for every `tiles: true`
layer in declaration order, including empty groups. Tile numbers start at zero
and continue across groups.

A body needs one positive finite `size` or `radius`. Use a separate body
instance for each entity. Assign `Velocity` in units per second and call
`Move(id, seconds)` in a fixed order. Only the mover's `blocks` list applies.
Later movers see earlier positions. A blocked axis loses its velocity.
`StartedOverlapping` flags initial penetrations, which the sweep ignores.
Use `Teleport(id, center)` for an explicit reposition. It updates the index
and clears the last move. A disabled body never blocks or participates in
queries and contacts. Walls can therefore open without leaving the world.

Keep deliberate steps and gaps larger than the contact tolerance. Near the
origin a step of 0.001 blocks a sliding body, but a gap or step smaller than
0.0001 may be indistinguishable from contact. Farther from the origin, allow
more space for rounding.

Work along the axis that separates the shapes. Each shape contributes
`(abs(center) + extent) / 8388608 + float.Epsilon` in world units, where
`extent` is half the box size or the sphere radius along that axis. Add the
two contributions. For flat faces add another `1/32768` per shape, giving a
total of `roundoffA + roundoffB + 2/32768`. A body can slide across a join
without being pushed toward the opposite wall of a tight passage. This also
covers a ball whose leading arc reaches the next tile just before its center
crosses the join. If gravity presses the ball into the floor, it can still
slide onto the next tile while its center is over the old face. An oblique
push into an isolated corner stops at the curved boundary.

Rays and curved distances use only the rounding bounds. For an edge, vertex
or pair of spheres, the distance must stay below the combined radius even
after increasing each axis gap by its rounding bound to count as a strict
overlap. Rays include rounded boundaries so they cannot leak through a join.

For example, two boxes of width 2 centered at X = 10000 and X = 10002
share a face. Their flat contact tolerance is about 0.002446. Moving the
second center to 10002.001 opens a gap of just 0.0009765625 after rounding
to `float`, so the faces still count as touching. At 10002.01 the actual gap
is 0.009765625, large enough to keep them separate.

For a second example, a floor centered at Y = -9.8 with thickness 20 has
the same intended top as a plank centered at Y = 0.1 with thickness 0.2.
A body of height 1 stands at Y = 0.7. For the body and plank the vertical
tolerance is about `(0.7 + 0.5 + 0.1 + 0.1) / 8388608 + 2/32768`, or
0.0000612. A step of 0.001 here blocks the body.

Call `StepContacts` once per increasing tick after movement. A pair touches
when either layer requests it and the shapes meet, including a shared
boundary. Read `Events` before the next step. An old pair exits when a body
is disabled, removed or changes layer. A replacement with the same ID has a
new spawn order. Touches are sampled at the end of the tick. Use a cast for a
fast shot that could cross a pickup between ticks.

## Inspect a shot before moving

```csharp
var space = CollisionSpace3D.For(World);
var start = Body("hero").Center;
var travel = new Vector3(4, 0, -.5f);
var point = space.Raycast(start, travel, "wall", "hero");
var crate = space.CastBox(start, Vector3.One, travel, "wall", "hero");
var ball = space.CastSphere(start, .25f, travel, "wall", "hero");
var buffer = new CollisionTarget3D[8]; // Reuse this buffer between queries.
int boxes = space.OverlapBox(start, new Vector3(2), buffer, "item", "hero");
int spheres = space.OverlapSphere(start, 1, buffer, "item", "hero");
```

A cast returns the nearest target, point on the target, outward normal and
fraction of the displacement. An interior start gives fraction zero, the
starting center and a zero normal. A ray also counts a boundary start and a
grazing hit. A swept shape must enter the interior. An endpoint exactly on a
face counts when the motion points inward. For ties, terrain comes first in
registration order, then entities in spawn order. Overlap queries write in
that order and return the full count even if the buffer is short. Each call
overwrites the relevant prefix.

`Camera3D.ScreenRay(pixel, width, height)` uses the same top-left origin as
`TryProject`. Supply coordinates in the rendered viewport, including its
edges. Outside points and nonpositive dimensions throw. Multiply the unit
direction by a reach before calling `Raycast`. Camera matrices can round
differently across systems. Record the selected entity ID or tile number as
input when a pick changes the game. The example only displays the pick in
`State()`. It never uses screen-space results to advance the simulation.
