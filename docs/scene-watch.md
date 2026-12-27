# Edit scenes and images while playing

Run these commands in a generated starter project. The first two check the source files. The third opens a live SDL window. Edit `data/level.json`, `data/images.json` or a referenced PNG, then close the window and run the last command with the files that were applied. Choose a fresh recording name.

```sh
dotnet run -- validate --data data
dotnet run -- images --data data
dotnet run -- play --data data --watch true --record live.json
dotnet run -- run --data data --replay live.json
```

`--data DIR` selects the original files for all commands that read scenes, images or sounds. The player looks up the configured default scene and the two manifests by filename in DIR. Relative entries resolve beside their manifest. An explicit `--scene FILE` takes priority and resolves from the working directory as usual. The same selection applies to legacy Windows play and capture. Fonts, bindings, replay paths and files read directly by game code (including SKYWAY HLSL) keep their existing locations.

| Files | When changes take effect |
|---|---|
| Scene, list and all scenes named in the list | With `--watch true` and either `--scene` or `--data` |
| Image manifest, regions, clips and their PNGs | With both `--watch true` and `--data` |
| Sounds, music and sound manifest | Restart the player |
| Fonts, input bindings and code | Rebuild as needed and restart the player |

For [the two-level example](scenes.md) run this in the modified project.

```sh
dotnet run -- play --scene data/list.json --data data --watch true
```

Adding or removing entries updates the monitored files. Each replay uses the latest list's `start`. Pass `--start-scene NAME` to keep a particular starting room even after changing the list. Removing that room rejects the edit.

## Watch only the scene

In a generated project, run this from the directory containing `data/level.json`. Leave the SDL window open and save edits to that exact file.

```sh
dotnet run -- play --scene data/level.json --watch true
```

For a quick check in a new starter, leave the player at rest. In `resources` → `starter.rules`, change `goal` from 120 to 0 and save. The window stays open. Wait for the error, change the goal to 240 and save again. Hold D to move. Changing the goal while playing moves the progress marker, even if the same number of steps was taken.

The explicit scene path keeps the game watching the source you edit. The default scene is a build output copy. Linux and Windows both use the SDL window by default. Watching requires either `--scene` or `--data`. An incompatible renderer, missing arguments or unsupported game returns exit code 2.

## Read a running game from another process

Start the player as a child process with separate pipes for standard output and standard error. Keep it running in the background. Drain both streams concurrently. Read UTF-8 lines from stderr while editing and parse each JSON result as it arrives. Stdout carries the normal single result when play ends. When using `dotnet run`, the SDK can print its own build messages before the player starts.

Skip stderr lines that do not start with `{`. Native libraries such as ALSA can write their own diagnostics to stderr. Watching a single scene without `--data` produces the following lines for the two goal edits at tick zero.

```json
{"ok":false,"errors":[{"path":"$.resources['starter.rules'].goal","message":"Expected 1 through 500 inclusive.","component":"starter.rules"}],"errorCount":1}
{"ok":true,"tick":0,"sceneHash":"2a5d2fcacecaf393e72ddf3eaeb39c0daeb095fecd5e89f26bc03f73cb4a253a","hash":"7cbe5ce2ae403921707a5d44e15a83ae42e040ac795b91c33a37befd7bea3c5f","finished":false}
```

`sceneHash` identifies the canonical scene and `hash` identifies the simulation snapshot at `tick`. A replay or drawing failure reports `ok: false`, `tick` and `error`. Correct the file and save again. Restoring the active scene after a failed edit emits one success line with the current state and leaves the game and recording untouched.

For a list or watched images, each line also contains `changedFiles` (up to 20 sorted paths with `/` separators), `changedCount` (including added and removed dependencies) and `replayed` (true for an installed replay). Paths are relative to the image manifest directory when watching images, otherwise to the scene list directory. An edit failure includes `file` and `path` for the first problem. A stable failed save produces one line. Fix the files in any order. Only a complete, valid set takes effect.

## Record and reproduce the round

Choose a new recording filename. Close the window after playing, then run the second command with the last successfully applied scene.

```sh
dotnet run -- play --scene data/level.json --watch true --record round.json
dotnet run -- run --scene data/level.json --replay round.json
```

If the last edit failed, restore the previous valid file first. The recording contains its scene hash and the inputs for the current round. Keep the matching scene for replay.

## What happens on save

- A worker scans the full set about every 125 ms and waits for two matching reads. Replacing a file by rename works. Missing or locked files are retried. Scene and manifest text is read on every scan. A PNG is read again when its size or modification time changes. Its content hash determines whether to decode and upload it. Preserve a new timestamp if replacing a PNG with one of the same size.
- An image-only change checks the scene references and draws a trial frame. A successful update swaps the images together between frames. Tick, game state and recorded inputs stay unchanged. Whether the update succeeds or fails, pending clicks, key taps and sampled gamepad presses carry over once to the next live tick. Upload time does not cause extra ticks. If a new clip and its scene reference are saved separately, the next scan sees both edits.
- The player builds a fresh game from one snapshot of all the scene files using the original seed. It replays the inputs from tick zero in short batches. Window events and close requests continue. Live controls and time are suspended during catch-up. The replay produces no sound.
- The final frame is checked and the files are read again before installing the game, recording and metadata together. If the file changed, the candidate is discarded. Failed edits leave the previous round intact.
- If the new scene ends earlier, inputs stop at its final tick. If the previous scene had ended but the new one has not, play can continue. Restart uses the new scene. Pause and mute survive the edit. SUNPOST also replays inputs from a loaded save and rejects saves from a different scene.
- Watching keeps inputs in memory even without `--record`.

## Custom games

Supply `GameCli.LoadSceneText` to construct a new game from the provided JSON string and seed. Use the same initialization as the normal loader. Supply `PlaySession.Replace` to update the game and input tape held by the session, reset interpolation and start sound rules against the new game. Prepare any fallible resources before replacing either reference. The four templates include these hooks.
