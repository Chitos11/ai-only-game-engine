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
