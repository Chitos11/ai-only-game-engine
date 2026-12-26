# Scene prefabs

In a format 1 scene, use `prefabs` to share starting components between entities. Definitions belong to one file. The experimental C# `Prefab` in `SceneSet.cs` is a separate factory API. Loading a scene creates ordinary independent entities and provides no runtime spawning or live link to a definition.

## A complete RELAY example

Save this as `drones.json` and leave the shipped level unchanged. Change `drone`'s radius to resize both drones. Change `west`'s position to move just that one.

```json
{
  "format": 1,
  "resources": { "relay.rules": { "timeLimitSeconds": 30, "speed": 240 } },
  "prefabs": {
    "body": {
      "components": {
        "engine.circle2d": { "position": { "y": 184 }, "radius": 14 }
      }
    },
    "drone": {
      "prefab": "body",
      "components": {
        "engine.circle2d": { "radius": 17, "edges": "bounce" },
        "relay.actor": { "kind": "drone" }
      }
    }
  },
  "entities": [
    { "id": "player", "prefab": "body", "components": {
      "engine.circle2d": { "position": { "x": 112 } }, "relay.actor": { "kind": "ship" }
    } },
    { "id": "goal", "prefab": "body", "components": {
      "engine.circle2d": { "position": { "x": 224, "y": 96 } }, "relay.actor": { "kind": "node" }
    } },
    { "id": "west", "prefab": "drone", "components": {
      "engine.circle2d": { "position": { "x": 360 } }
    } },
    { "id": "east", "prefab": "drone", "components": {
      "engine.circle2d": { "position": { "x": 752, "y": 288 } }
    } }
  ]
}
```

## Inspect without a window

`scene` shows the file's values with defaults applied to queried entities. Use `run --ticks 0` or `inspect --ticks 0` to see changes made by the game during startup.

Run these from the repository root. Each successful command prints one JSON line. For generated projects omit `--project samples/Relay`. A game with a custom scene format returns an explanation and exit code 2.

```sh
dotnet run --project samples/Relay -- scene --scene drones.json
dotnet run --project samples/Relay -- scene --scene drones.json --prefab body --from 0 --limit 2
dotnet run --project samples/Relay -- scene --scene drones.json --entity west
```

- The summary gives `entityCount` and each definition's parent (`prefab`) and `uses`. Counts include every direct or indirect user. Here `body` has four users and `drone` has two.
- `--prefab NAME` shows merged input components, which can still be incomplete, and entity IDs in spawn order. The first page above contains `player` and `goal`. Use `next` for the next page. The default starts at zero and returns up to 100 IDs.
- `--entity ID` gives the complete components including defaults. Keys in `sources` are paths relative to the entity. A missing entry means that value came from the entity itself. In `west`, `components['engine.circle2d'].position.x` is local, `components['engine.circle2d'].position.y` comes from `$.prefabs['body'].components['engine.circle2d'].position.y`, and `components['relay.actor'].collected` is `default`. The radius comes from `$.prefabs['drone'].components['engine.circle2d'].radius`.

## Resolution and errors

Names are case sensitive and must contain a non-whitespace character. A definition can inherit one other definition via `prefab`. Forward references work. Each chain can include at most 16 definitions. An entity without `prefab` must specify `components`. An entity with `prefab` can omit it.

1. Start at the oldest base. In each layer, `"remove": ["relay.actor"]` drops that entire inherited component. Each name must be present in the base, occur once and have no definition in the same layer. Removal requires a parent.
2. Apply `components` from that layer. Registered objects merge recursively by field. Arrays, lists, dictionaries, scalars, enum values and explicit `null` replace the entire previous value. Null must be valid for the target. Collection elements must be complete.
3. Spawn in `entities` order. Inherited components keep their slots when patched. New components append in declaration order. Deserialize the final values separately for each entity, including all mutable collections.

Only registered, scene-eligible components may appear in a definition. Put resources in `resources` and keep runtime-only state out of the file. Add the registered version to `types` for every version other than 1, including in unused definitions.

The loader checks names, types and ranges even in unused definitions. A shared bad value is reported once at its source. An override error points to the overriding layer. Game rules follow the source of the named field. Missing required fields and constructor checks on the completed component point to `$.entities[index].components['name']` and include the entity ID.

Use `describe` for the scene schema and `validate --scene drones.json` for the final decision. The schema permits partial object fields in definitions and overrides. The loader also resolves names, reports cycles in chain order, checks depth and inherited removals, and verifies the completed values and game rules. A partial definition can be valid by itself yet leave a required field missing in a particular entity.

Scene hashes are calculated from the normalized file content before expansion. Converting a level to prefabs changes its scene hash even when every simulated tick has the same state hash. Keep the original level with its replays and saves.
