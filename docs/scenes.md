# Scene lists

Use one active world for a title, levels and results. The list names its default start and maps case-sensitive names to JSON files. The CLI reads all the files at startup. Paths must be relative to the list directory, use the exact spelling on disk and stay inside the directory without following symbolic links. Each file owns its own prefabs. Use an ordinary scene file for live editing with `--watch true`. Watching a list exits with code 2.

## Try two levels

From the engine root, generate a new project.

```sh
dotnet run --project src/Engine.Tool -- new --template starter --name TwoRooms --out ../TwoRooms
cd ../TwoRooms
```

Replace `Demo.cs` and add the three JSON files below. Keep the generated entry point, drawing code, input and replay files.

### `Demo.cs`
```csharp
using Engine.Core;

namespace Starter;

internal readonly record struct Input(bool Right);
internal sealed class Position { public int X { get; set; } }
internal sealed record Door([property: SceneReference] string Target);
internal sealed record Rules([property: ComponentRange(1, 500)] int Goal);
internal sealed class Score
{
    public int Points { get; set; }
    public uint Roll { get; set; }
}

internal sealed class Demo : Simulation<Input>
{
    private readonly string _source;
    private Position Player => World.Read<Position>()[0];
    private Score Score => World.GetResource<Score>();
    public int X => Player.X;
    public int Goal => World.GetResource<Rules>().Goal;
    public override bool Finished => X >= Goal && !World.Entities[0].Has<Door>();
    protected override IEnumerable<string> CarryResources => ["starter.score"];

    public static void RegisterComponents(ComponentRegistry registry)
    {
        registry.Register<Position>("starter.position");
        registry.Register<Door>("starter.door");
        registry.RegisterResource<Rules>("starter.rules");
        registry.RegisterResource<Score>("starter.score", runtimeOnly: true);
        RandomStreams.Register(registry);
    }

    public Demo(string scene) : base(60)
    {
        _source = scene;
        RegisterComponents(Components);
        LoadScene(scene, (world, errors) =>
        {
            if (errors.HasInputErrors) return;
            if (!world.HasResource<Rules>())
                errors.ResourceError("starter.rules", "Supply a goal.");
            if (world.Entities.Count != 1 || !world.Entities[0].Has<Position>())
                errors.EntitiesError("Use one player with a position.");
        });
        World.AddResource(new Score());
        World.AddResource(new RandomStreams(123));
    }

    public Demo Restart() => RestartScenes() ? this : new(_source);

    protected override void Update(Input input)
    {
        if (!input.Right) return;
        Player.X++;
        Score.Points++;
        Score.Roll = World.GetResource<RandomStreams>().GetStream("level").NextUInt32();
        if (X >= Goal && World.Entities[0].Has<Door>())
            RequestScene(World.Entities[0].Get<Door>().Target);
    }

    public object Snapshot(string? id)
    {
        if (id != null) World.Find(id);
        return new { x = X, goal = Goal, score = Score.Points, roll = Score.Roll, won = Finished };
    }
}
```

### `data/list.json`
```json
{"format":1,"start":"one","scenes":{"one":"one.json","two":"two.json"}}
```

### `data/one.json`
```json
{
  "format":1,
  "resources":{"starter.rules":{"goal":3}},
  "entities":[{"id":"player","components":{
    "starter.position":{"x":0},"starter.door":{"target":"two"}
  }}]
}
```

### `data/two.json`
```json
{
  "format":1,
  "resources":{"starter.rules":{"goal":6}},
  "entities":[{"id":"runner","components":{"starter.position":{"x":3}}}]
}
```

Run the following commands from the new project. At tick 3 the second scene starts with 3 points. The replay ends there at tick 6 with 6 points. Starting in the second scene skips the first three points.

```sh
dotnet run -- validate --scene data/list.json
dotnet run -- scene --scene data/list.json --start-scene two --entity runner
dotnet run -- run --scene data/list.json --replay data/win.json
dotnet run -- run --scene data/list.json --start-scene two --replay data/win.json
```

## Loading and changing scenes

Set `GameCli.LoadSceneText` to a factory that creates a fresh game for the supplied text and seed. The templates already supply it. For an in-memory game use `SceneList.Parse(json, readScene)` with your own trusted text resolver, then `Demo.FromScenes(list, text => new Demo(text), start)`. Parsing returns null for an ordinary scene. All scenes must use the same registrations and tick rate. Keep constructors free of global state and file access.

| Event | Initial world and resources | Hooks in order |
|---|---|---|
| List load | The factory runs once per file. Each game calls `LoadScene` with its rules and adds any runtime-only defaults. The engine stores each fresh world as snapshot bytes. | The selected start gets a fresh copy, then `PrepareScene()`, then `OnRestored()`. |
| End of an update with a request | Load a fresh copy for the target. Old entities are discarded. Named resources from `CarryResources` and `engine.random` are copied through registered snapshot serialization. Their copies replace any target defaults when present. | `PrepareScene()`, then `OnRestored()` |
| `RestoreSnapshot` | Use the saved world, clock, scene and entry tick, including runtime-only resources. | `OnRestored()` only |
| `RestartScenes()` | Return to the selected start at tick zero with fresh defaults and no carry. | `PrepareScene()`, then `OnRestored()` |
| Failed entry or rebinding | Keep the original world as it stood after the last system, including its resource instances and random streams. Clear the pending request. | `OnRestored()` rebinds the old state. The exception identifies the failed input tick. |

Use `PrepareScene` for visit-specific runtime resources. Use `OnRestored` only to rebind cached references such as the current player or camera. Keep all changing game state in snapshot-compatible registered components and resources. An ordinary update exception leaves changes made up to that point in place. Failed scene preparation discards the candidate world. The completed tick count stays unchanged. External effects and mutable fields outside the world cannot be rolled back. An ordinary single-file game retains its original load and restart behavior.

Call `RequestScene(name)` during an update. All remaining systems see the old scene until the tick completes. Repeating the same request once or more enters that scene once, including a self-transition. Different destinations in one tick or an unknown name raise an error. Finished games stop stepping. `Tick` counts updates across visits and `Tick - SceneStartTick` gives elapsed ticks here. Both scene identity and entry tick affect the state hash.

Mark string fields with `[SceneReference]` or use `[property: SceneReference]` on record parameters. The list checks the targets, permits cycles and reports unreachable names as information. `scene` and `validate` show counts and links for the whole list. Use `--start-scene NAME` to select a scene for inspection or play. With `verify --cases FILE` it sets a default. Each case can supply its own `startScene` instead. An explicit choice must match the replay's recorded start. Reachability uses that selected start. Code-only transitions are invisible to this check.

## Recording and windows

```sh
dotnet run -- play --renderer sdl --scene data/list.json --record round.json
dotnet run -- run --scene data/list.json --replay round.json
dotnet run -- trace --scene data/list.json --replay round.json --out round.jsonl
dotnet run -- diff --before round.jsonl --scene data/list.json --replay round.json
```

Hold D, then press Escape. A recording remembers the selected start. Replays reject conflicting overrides. The content hash covers the default start and every named scene, including unvisited ones. Renaming files or changing JSON whitespace preserves the hash. Replay errors name changed scenes. Inspect the `scene` and `sceneStartTick` fields of `run`, `inspect`, `snapshot`, `trace` and `frame`. When a changed door causes a later scene divergence, `diff` reports the first differing state in `tick` and the first compared tick with different scenes in `firstSceneTick`. To check the transition, save `[{"tick":2,"scene":"one"},{"tick":3,"scene":"two"}]` as `rooms.json` and run `dotnet run -- verify --scene data/list.json --replay data/win.json --checks rooms.json`.

Window hosts should record each input before stepping and call `SoundProfile.Session.Collect()` once after each update. It resets its baseline on entry without comparing against the departing scene. Use [OnEnter and Music](music.md) to issue a one-time effect and to select the track in the new state. SDL uses `DrawFrame` on entry, bypassing interpolation. Clear any position history and scene-specific drawing caches when `World` changes, even between two updates in one display frame. Custom hosts should draw the new world directly on entry. Restart with `RestartScenes()`, clear the tape and position history, and start a new sound session. Reset the same caches and sound rules after a manual snapshot restore.
