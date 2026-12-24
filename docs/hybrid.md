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
field or property. The scene loader checks these bounds, including nested values.
Inspection includes public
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
omit `inspect`, `snapshot`, `trace` and `diff`. The existing `Inspect` callback still supplies the game's own
snapshot for `run` and `verify`.

## Loading a registered scene

All templates load `data/level.json` through the component registry. Start with
[the minimal game](../templates/starter/Demo.cs) and [its scene](../templates/starter/data/level.json).
The player owns `starter.position`. The world owns `starter.rules`, including
the goal from 1 to 500. Both properties read from the current world, so
restoring a snapshot also restores the values used in the next update.

Use the same `Health` and `CircleBody2D` registrations shown above. The following
is a complete input for a game with those registrations. RELAY also needs
`relay.rules`, one ship and at least one node. See its [scene](../samples/Relay/data/level.json).

```json
{
  "format": 1,
  "types": { "demo.health": 2 },
  "resources": {},
  "entities": [
    { "id": "player", "components": {
      "demo.health": { "points": 80 },
      "engine.circle2d": { "position": { "x": 112, "y": 280 }, "radius": 14 }
    } }
  ]
}
```

The engine spawns entities in array order. Supply `format`, `resources` and
`entities` even when a collection is empty. Use the registered JSON names and
case. Every name omitted from `types` defaults to version 1, so the version 2
registration above needs an explicit entry. Optional members keep their
constructor or initializer defaults. The circle starts with zero velocity
and clamped edges. Supply every coordinate of a vector, including vectors in
lists and nested objects. For instance, omit `velocity` or write
`"velocity": { "x": 0, "y": 0 }`. A `Vector3` also needs `z` and a `Vector4`
needs both `z` and `w`. These requirements appear in the `scene` schema.
A scene has no tick, spawn sequence numbers or runtime
progress. Use a snapshot to resume a running game.

```csharp
// In the constructor of a Simulation<TInput>, before adding runtime state
RegisterComponents(Components);
LoadScene(sceneJson, (candidate, errors) =>
{
    foreach (var entity in candidate.Entities)
        if (entity.Has<Health>() && entity.Get<Health>().Points == 0)
            errors.EntityError(entity.Id, "demo.health", "Start with positive health.", "points");
});
```

Use `registry.CreateWorldFromScene(sceneJson)` for a new standalone world.
`LoadScene` requires a fresh simulation with an empty world. Validation runs
on a candidate world and a failed load leaves the original untouched. Keep
the callback read-only. When `errors.HasInputErrors` is true, some values
could not be loaded. Check independent rules on the available data and
avoid inferring that a failed value is missing. Use `ResourceError` for a
resource and `EntitiesError` for a constraint on the whole array. Pass a null
component to `EntityError` for an error in an entity's combination of roles. Add
runtime state after the scene succeeds. Register it with
`registry.RegisterResource<Progress>("demo.progress", runtimeOnly: true)`
to keep it available for inspection and snapshots while excluding it from scenes.

Set `GameCli.RegisterComponents` and leave `SceneType` unset for `describe` to
return `registry.DescribeScene()` in `scene`. A supplied `SceneType` selects the
existing game-specific schema. The generated schema describes the JSON
structure. Run `validate` to check unique IDs, constructor restrictions and
game rules as well.

Catch `SceneLoadException` to read `ErrorCount` and `Errors`. CLI input failures
exit with code 2 and include `error`, `errorCount` and up to 20 `errors` in file
order on stderr. An invalid JSON document produces one syntax location.
For example, setting `points` to 101 produces a diagnostic like this.

```json
{
  "path": "$.entities[0].components['demo.health'].points",
  "entity": "player",
  "component": "demo.health",
  "message": "Expected 0 through 100 inclusive."
}
```

Follow `path` to fix the field. Check `allowed` for valid names or enum values.
Resource errors omit `entity`. A successful `report --scene bad.json --out issue.md`
still exits with code 0 for draft creation. Its local JSON includes the scene
errors and its draft lists locations without copying IDs or raw messages.
Review and redact the draft before sharing it.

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

## Recording and replay

Use the Windows desktop build to record. Both Windows and Linux can replay the
same inputs, including v2 recordings. See [platform checks](platforms.md) for
the exact traces compared on x64.

`play --record FILE.json` reserves a new file before play. It captures the
scene hash, tick rate, versions and optional seed at startup. Append input
before each `Step` so a failed update can be reproduced. On restart, rebuild
the game from the **same initial scene and seed** and call `tape?.Clear()`.
Keep the original scene in memory during play. Reopening its path could load
an edit made halfway through the session. The file holds only the last round,
including its failing input if play ended with a handled exception.

The bundled v1 files are arrays of positive-length input segments. A v2
object has `format: 2`, `engineVersion`, `gameVersion`, `sceneHash`, `tickRate`
and the same array in `inputs`. Include `seed` exactly when the world contains
`RandomStreams`. Omit it entirely otherwise. See the [RELAY example](../README.md#기록-v2와-재생-조건).
Use the standalone `replay` schema from `describe` to check either form.

For example, convert the bundled RELAY inputs using Engine.Core and the
original level. The caller must know the conditions of a v1 recording.

```csharp
using Engine.Core;
using Relay;

var path = "samples/Relay/data/level.json";
var game = RelayGame.Load(path);
var legacy = Replay<Move>.Read("samples/Relay/data/hit.json");
var initial = ReplayMetadata.Capture(game, SceneHash.FromFile(path));
using var output = new FileStream("round.json", FileMode.CreateNew, FileAccess.Write);
new Replay<Move>(legacy.Inputs, initial).Write(output);
```

`Replay<TInput>.Read(path)` and `Read(stream)` return `Format`, `Inputs` and
`Metadata` (null for v1). `Write(stream)` emits v1 when metadata is absent.
Stream ownership stays with the caller. Both directions check positive
segment lengths. Reading rejects missing, unknown or duplicate fields.

Run `validate --scene FILE` for the current `sceneHash` and `tickRate`.
Validation with a v2 replay includes the same hash. An explicit v1 replay
retains its original output. `SceneHash.Compute(bytes)` hashes compact UTF-8
JSON with SHA-256. It sorts object names ordinally, preserves array order,
decodes strings and normalizes numbers to signed digits and a power of ten
without rounding. Zero has one representation. Whitespace, a BOM, and
`1`, `1.0` or `1e0` as spellings of the same number do not affect the hash.
Explicit defaults remain part of the document. This applies to registered
and custom `SceneType` files alike. Non-JSON files use their original bytes.
For a loader that only takes a logical name, the CLI uses its UTF-8 text.

To opt into `--seed N`, supply `LoadWithSeed` alongside the existing `Load`
in the `GameCli` initializer, for example

```csharp
Load = path => new MyGame(File.ReadAllText(path), 0),
LoadWithSeed = (path, seed) => new MyGame(File.ReadAllText(path), seed),
```

The CLI uses this loader for every game instance. Initialize the world's
`RandomStreams` from that seed. The range is 0 through `RandomStreams.MaxSeed`
inclusive. New games and v1 playback default to 0. V2 supplies its recorded
seed, and a conflicting explicit seed fails. A game with only `Load` can
still have a fixed random resource. Its seed is recorded and must match on
playback. None of the four templates requires randomness or accepts `--seed`.

`run`, `verify`, `validate`, `inspect`, `snapshot`, `capture` (Windows), `report`, `trace` and `diff --replay`
check v2 before advancing. Different scenes fail with exit 2 and both
hashes. Use `--scene-mismatch allow` only for a deliberate comparison.
It cannot override a tick rate or seed mismatch, including a missing seed.
The engine and game versions come from the Core and simulation assemblies.
Differences before the first `+` produce warnings with both versions.
The JSON `warnings` array includes version differences and allowed scene differences.
A failed checkpoint still reports its warnings and exits 1.

## Comparing traces

Before editing, run `trace` with a reproducible input. After editing, run `diff`
with the same replay. The second command uses the baseline selection in memory.

```powershell
dotnet run --project samples/Relay -- trace --replay samples/Relay/data/win.json --out artifacts/before.jsonl
# Edit and rebuild the game.
dotnet run --project samples/Relay -- diff --before artifacts/before.jsonl --replay samples/Relay/data/win.json
```

For two saved runs, use `diff --before windows.jsonl --after linux.jsonl`.
This mode reads both files through their final lines without loading a scene.
Only live replay accepts `--scene`, `--scene-mismatch allow` and, for seeded games,
`--seed`. The v2 replay checks above still apply. Trace headers can differ in
engine version, game version, scene hash or seed. Inspect both values in
`conditions` even on exit 0. The tick rate and selection must match.

### Choosing what to record

```powershell
dotnet run --project samples/Relay -- trace --replay samples/Relay/data/win.json --from 90 --to 110 --every 3 --entity player --fields "engine.circle2d.position.x,relay.progress" --out artifacts/part.jsonl
```

- Tick 0 is the initial world. The inclusive defaults are 0 through the replay
  length, or 0 through 0 without a replay. Beyond the inputs the game receives
  default input. Sampling starts at `--from`. A positive `--every` defaults to 1.
  The final tick is always recorded, including when the game finishes early.
- Without filters each frame contains all registered entities and resources.
  `--entity ID` selects just that entity. Add resource names to `--fields` to
  include them. An entity can spawn or disappear between samples. If it never
  appears in the range, the command exits 2 and removes the new file.
- Field paths begin with a two-part registered name. Use dots for nested
  properties and zero-based brackets for array indices, e.g. `sunpost.map.rows[2]`.
  Unselected slots before a selected index appear as null. A whole registration
  selects its full value. Unknown registrations fail. A field never present in
  the range produces a warning in the summary.

### Reading the result

`trace` creates a new UTF-8 JSON Lines file and prints one summary. The format 1
header records the initial conditions and `selection`. Each frame contains `tick`,
the `input` that produced it (omitted at 0), the full `snapshot` hash in `hash`,
and the selected `inspect` values in `entities` and `resources`. All snapshot
validation rules apply. The last line records `tick` and `reason` (`range`,
`finished` or `exception`). A failed update leaves the last good frame followed
by the failed tick and exception type. Check `traceSaved` on stderr at exit 3.
Traces may contain private data. The issue draft never embeds them.

| Exit | Meaning |
| --- | --- |
| 0 | All `comparedTicks` samples and both endings match. |
| 1 | Read `tick` and `differences` for the first changed state. `input` separately identifies the first input change. Check `beforeEnd` and `afterEnd` for different endings. |
| 2 | Check stderr for invalid input, incompatible selections or tick rates, malformed rows, missing ticks or an incomplete file. |

Entities match by ID. A change in relative order is reported once. Fields
use exact tokens, including the sign of zero. The first 20 changes appear
in deterministic order with `differenceCount` for the total. A missing side
is marked by `missing`. If only the hash differs, `unselected` points outside
the selected values. With a full trace, `hashOnly` points to snapshot metadata
such as the next spawn order. For input-only or ending-only changes, `tick`
identifies that change. With sparse sampling the actual change can be earlier.
Record every tick from `lastEqualTick` to `tick` to narrow it down.

## Saving, restoring and comparing state

Save between ticks, outside `ForEach`. A snapshot contains the number of
completed ticks. After restoring tick 55, supply the input for tick 56.
The caller must construct the target game from the **same scene**. The engine
does not embed the level, input history or system definitions, or check scene
identity. Put every mutable value that affects replay in a component or resource.

```csharp
var game = RelayGame.Load("samples/Relay/data/level.json");
for (int i = 0; i < 55; i++) game.Step(new Move(1, 0));
byte[] saved = game.SaveSnapshot();
var resumed = game.Restart();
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

[SUNPOST](../samples/Sunpost/data/level.json) stores `timeLimit` (1–600 seconds)
and equal-width rows in `sunpost.map`. Each cell is 16 units wide and high.
Use `#` for walls and `.` for empty cells. Give the courier an `engine.boxbody2d`,
the mailbox a `sunpost.postbox` and each untaken letter a `sunpost.letter`.
After restoring, the game rebuilds the collision map from the restored rows,
rebinds the courier and updates the camera. Jump timing and delivery state
live in `sunpost.progress`.

F5 and F9 use a separate version 2 save slot. `Save` stores the initial scene
document and the input segments. `Resume` compares JSON values and replays
those inputs, so changes to indentation and line endings are safe. The old
slot stays on disk. R always reloads the scene originally passed to the game.

[SKYWAY](3d.md#editing-the-sample) stores `skyway.progress`, rebinds the pilot
and rebuilds collision boxes from the restored walls and the fixed deck.
Both games use components to identify roles, so renaming entities preserves
the game rules. Change any CLI selectors or expected IDs that reference them.

```powershell
dotnet run --project samples/Relay -- snapshot --replay samples/Relay/data/hit.json --ticks 55
dotnet run --project samples/Relay -- snapshot --scene samples/Relay/data/level.json --replay samples/Relay/data/hit.json --ticks 55 --out artifacts/relay-55.json
dotnet run --project samples/Sunpost -- inspect --replay samples/Sunpost/data/win.json --ticks 100
dotnet run --project samples/Skyway -- snapshot --replay samples/Skyway/data/win.json --ticks 100
```

The `snapshot` command prints `tick` and `hash`. The optional `--out` creates a new
`.json` file and refuses to overwrite one. Resume through the C# API with
`game.RestoreSnapshot(File.ReadAllBytes(path))`.
