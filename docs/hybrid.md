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
omit `inspect` and `snapshot`. The existing `Inspect` callback still supplies the game's own
snapshot for `run` and `verify`.

## World resources

Store mutable state shared by the whole game in a resource. Each world holds
one value per resource type. Component and resource names share a namespace.

```csharp
public readonly record struct Score(int Points);

// In RegisterComponents
registry.RegisterResource<Score>("demo.score", version: 1);

// In the game constructor
World.AddResource(new Score(0));

// In a system
var score = World.GetResource<Score>();
World.SetResource(score with { Points = score.Points + 1 });
```

`AddResource` rejects duplicates. `GetResource` and `SetResource` require an
existing value. Reading a struct returns a copy. A class can be mutated through
its reference. `describe` lists resource schemas and versions in `resources`.
`inspect` includes the registered resource values even when an entity or
component filter narrows the entity list. Its `unregistered` list still describes
components. Saving fails with a list of every unregistered component and resource.

## Seeded random streams

Give each independent rule a stream name. Drawing extra loot then has no
effect on spawn positions. Names match `[a-z][a-z0-9_]*`. The seed is an
integer from 0 through 9,007,199,254,740,991 inclusive. Pass it to the game
constructor and register the resource only in games that use it.

```csharp
// In RegisterComponents
RandomStreams.Register(registry);  // engine.random, version 1

// In the game constructor, after registering components
World.AddResource(new RandomStreams(seed));

// In a simulation tick
var rules = World.GetResource<RandomStreams>();
int x = rules.GetStream("spawn").NextInt(-10, 11);  // -10 through 10
var loot = rules.GetStream("loot");
uint roll = loot.NextUInt32();
float chance = loot.NextFloat();                   // [0, 1)
int[] cards = [1, 2, 3, 4];
loot.Shuffle(cards);                               // in place
```

Each stream uses `xoshiro128**`. Its four initial words depend only on the
seed and name. All handles for one name in the same resource advance the
same sequence. `GetStream` and `GetState()` leave the hash unchanged.
`GetState()` returns a copy of the four words before the next draw.
`NextInt(min, max)` requires `min < max` and draws from `[min, max)`.

`describe` shows the resource schema. `inspect` and snapshots contain the
seed and the four `uint` words of each stream that has drawn a value.
Reacquire the resource and its handles after restoring a snapshot. A stream
first used after a restore starts from the restored seed.

**Never draw from a game stream in rendering or effects code.** Frame counts
can vary between runs. Create a separate instance once in the view and keep
it outside the world so these draws stay out of snapshots and state hashes.

```csharp
// In the view
private readonly RandomStreams _effects = new(42);
private float SparkAngle() => _effects.GetStream("sparks").NextFloat() * MathF.Tau;
```

## Saving, restoring and comparing state

Save between ticks, outside `ForEach`. A snapshot contains the number of
completed ticks. After restoring tick 55, supply the input for tick 56.
The caller must construct the target game from the **same scene**. The engine
does not embed the level, input history or system definitions, or check scene
identity. Put every mutable value that affects replay in a component or resource.

```csharp
var game = new RelayGame(level);
for (int i = 0; i < 55; i++) game.Step(new Move(1, 0));
byte[] saved = game.SaveSnapshot();
var resumed = new RelayGame(level);
resumed.RestoreSnapshot(saved);
Console.WriteLine(game.StateHash() == resumed.StateHash()); // True
resumed.Step(new Move(1, 0));
Console.WriteLine(resumed.HitBy); // west on the default level
resumed.RestoreSnapshot(saved);  // rewind the same instance to tick 55
```

Format 1 is a UTF-8 JSON document. `types` maps each used name to its exact
version. `entities` retains spawn order, including each `id`, `order` and
`components`. The document also stores `resources`, `tick` and `nextOrder` so
future spawns keep their sequence after removals. Object keys use ordinal
order. Array order is significant. `StateHash()` computes lowercase SHA-256
over these exact bytes on demand. `Step` does no hashing.

Snapshot collections must be single-dimensional arrays or the exact types
`List<T>`, `Queue<T>`, `Dictionary<TKey, TValue>`, `SortedDictionary<TKey, TValue>`
or `HashSet<T>`. Use the default comparer for dictionaries and sets. Saving
and hashing reject other collections, subclasses and custom comparers, even
in nested values. These checks leave inspection and format 1 reads unchanged.
Iteration order for `Dictionary` and `HashSet` can change after restoration.
Keep game rules independent of that order. Use a list when order matters.

Restore constructs a separate world, checks the format, names, versions,
orders, IDs and serialized values, then swaps the world and tick. Invalid
input leaves the previous state intact. Discard old world, entity and component
references after success. Override `OnRestored()` only to rebind cached
references, as RELAY does for its ship. If rebinding throws, the engine
restores the previous world and tick and calls the hook again for that world.

Use concrete data types with public writable properties, writable public
fields or matching JSON constructor arguments. For structs with read-only
state, select the constructor with `[JsonConstructor]`. Every serialized
member must be recoverable, including members whose current value is zero
or null. Use finite numbers and store entity IDs in place of `Entity` or
`World` references. Shared object identity is lost. Two components pointing
to the same object receive independent copies after restoration. Keep
constructors and accessors free of side effects.

`SaveSnapshot()` and `StateHash()` reject hidden instance fields, including
private fields in base classes and nested values. A computed getter over a
private field does not save that field. A serialized auto-property covers its
backing field. Mark a disposable cache with `[JsonIgnore]` on the field or
auto-property and recompute it after restore. Use the exact declared type
for components, resources, members, list elements and dictionary values.
Interfaces, abstract types and polymorphic values cannot be saved. You can
still use `inspect` to see the registered JSON fields.

SUNPOST keeps jump timing and delivery state in `sunpost.progress`. It rebinds
the courier and follows its restored position. Its existing `Save` and `Resume`
methods still use the input history. SKYWAY stores `skyway.progress`, rebinds
the pilot and rebuilds collision boxes from the restored walls.

```powershell
dotnet run --project samples/Relay -- snapshot --replay samples/Relay/data/hit.json --ticks 55
dotnet run --project samples/Relay -- snapshot --scene samples/Relay/data/level.json --replay samples/Relay/data/hit.json --ticks 55 --out artifacts/relay-55.json
dotnet run --project samples/Sunpost -- inspect --replay samples/Sunpost/data/win.json --ticks 100
dotnet run --project samples/Skyway -- snapshot --replay samples/Skyway/data/win.json --ticks 100
```

The `snapshot` command prints `tick` and `hash`. The optional `--out` creates a new
`.json` file and refuses to overwrite one. Resume through the C# API with
`game.RestoreSnapshot(File.ReadAllBytes(path))`.
