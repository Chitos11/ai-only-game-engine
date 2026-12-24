# Hybrid component API

Create a scene through entities. Process the same data in systems without a copy or a synchronization step.

```csharp
using Engine.Core;

var world = new World();
var player = world.Spawn("player").Add(new Position(10)).Add(new Velocity(4));
world.Spawn("tree").Add(new Position(50));

world.ForEach<Position, Velocity>(static (Entity _, ref Position p, ref Velocity v) =>
{
    p.X += v.X;
});
Console.WriteLine(player.Get<Position>().X); // 14

record struct Position(int X);
sealed record Velocity(int X);
```

## Choosing an API

| Operation | API | Semantics |
| --- | --- | --- |
| Address one object | `world.Find(id).Get<T>()` | IDs are case-sensitive. Classes return references and structs return copies. |
| Inspect components with LINQ | `world.Components<T>()` | Enumerates in entity spawn order. |
| Scan one type | `world.Read<T>()` | A read-only span over the current column. Obtain a fresh span after a structural change. Class instances remain mutable. |
| Change stored values | `world.ForEach<T>()` | The callback gets an entity and a writable reference to a component. |
| Match two types | `world.ForEach<T, U>()` | Visits the intersection once in spawn order. The two types must differ. |

Each world owns one column for each component type. Structs occupy adjacent slots. Classes occupy adjacent references. Adding a component late or removing an entity may shift rows to keep a stable order. Queries merge ordered columns in linear time. This favors repeated scans over high-frequency spawning and despawning.

Keep structural changes outside a `ForEach` callback. Collect IDs during the query, then call `Remove` after it finishes. A removed entity stays detached even if another entity reuses its ID. World mutation is single-threaded.

## Ordering systems

For a small game, override `Simulation<TInput>.Update`. For a pipeline, derive from `SystemSimulation<TInput>` and call `AddSystem` in the constructor. Registration closes at the first tick. Systems receive the same input in order. Setting a terminal state stops later systems on that tick. The clock advances once for the completed tick.

See [RELAY](../samples/Relay.Game/RelayGame.cs) for an example with a struct actor and a class body. [HybridTests](../tests/Engine.Tests/HybridTests.cs) cover sparse joins, ordering and removal.

## Registering and inspecting components

Each simulation owns a `Components` registry. Define the registrations once, call
`RegisterComponents(Components)` in the game constructor and set
`RegisterComponents = MyGame.RegisterComponents` in the `GameCli` initializer.
The CLI calls the same method on an empty registry to discover commands and
schemas without opening a scene. Keep it independent of the level.

```csharp
public readonly record struct Health([property: ComponentRange(0, 100)] int Points);

// In MyGame
public static void RegisterComponents(ComponentRegistry registry)
{
    registry.Register<Health>("demo.health", version: 2);
    registry.Register<CircleBody2D>("engine.circle2d");
}
```

Use a unique type and a unique `namespace.name`. Each part begins with a
lowercase ASCII letter and can continue with lowercase letters, digits or
underscores. Versions start at 1, the default. Attach instances as usual with
`World.Spawn("player").Add(new Health(80))`. The next inspection includes
the new component automatically.

`describe` lists each name, version and JSON Schema in `components`.
`ComponentRange` adds inclusive `minimum` and `maximum` metadata to a numeric
field or property. It does not enforce the range. Inspection includes public
fields (including vector coordinates) and readable properties. It skips
computed getter-only properties such as `Bounds` and retains getter-only
auto-properties such as `Radius`. Use `[JsonIgnore]` for private game data
exposed by public members.

```powershell
dotnet run --project samples/Relay -- describe
dotnet run --project samples/Relay -- inspect --scene samples/Relay/data/level.json --replay samples/Relay/data/hit.json --ticks 55 --entity player
dotnet run --project samples/Relay -- inspect --component relay.actor
```

The first inspection returns `{"x":332,"y":280}` at
`entities[0].components["engine.circle2d"].position`. Replay timing follows
`run`. The engine reads the world at the resulting tick, in spawn order,
with component keys in ordinal order. The same data is available through
`game.Components.Inspect(game.World, entityId, component)`.

Without a component filter, `unregistered` lists the selected entities'
unregistered components by `entity` ID and CLR `type` name. With
`--component`, only matching entities and the requested component appear.
Unknown IDs, unknown component names and filters with no matching instance
produce a JSON error on stderr and exit code 2. Games without registrations
omit `inspect`. The existing `Inspect` callback still supplies the game's own
snapshot for `run` and `verify`.
