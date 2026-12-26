# Edit a scene while playing

In a generated project, run this from the directory containing `data/level.json`. Leave the SDL window open and save edits to that exact file.

```sh
dotnet run -- play --renderer sdl --scene data/level.json --watch true
```

For a quick check in a new starter, leave the player at rest. In `resources` → `starter.rules`, change `goal` from 120 to 0 and save. The window stays open. Wait for the error, change the goal to 240 and save again. Hold D to move. Changing the goal while playing moves the progress marker, even if the same number of steps was taken.

The explicit scene path keeps the game watching the source you edit. The default scene is a build output copy. On Linux, SDL is the default for play. On Windows, use `--renderer sdl` because the default desktop window does not support watching. An incompatible renderer, missing scene argument or unsupported game returns exit code 2.

## Read a running game from another process

Start the player as a child process with separate pipes for standard output and standard error. Keep it running in the background. Drain both streams concurrently. Read UTF-8 lines from stderr while editing and parse each JSON result as it arrives. Stdout carries the normal single result when play ends. When using `dotnet run`, the SDK can print its own build messages before the player starts.

Skip stderr lines that do not start with `{`. Native libraries such as ALSA can write their own diagnostics to stderr. The two edits above produce these JSON results at tick zero.

```json
{"ok":false,"errors":[{"path":"$.resources['starter.rules'].goal","message":"Expected 1 through 500 inclusive.","component":"starter.rules"}],"errorCount":1}
{"ok":true,"tick":0,"sceneHash":"2a5d2fcacecaf393e72ddf3eaeb39c0daeb095fecd5e89f26bc03f73cb4a253a","hash":"7cbe5ce2ae403921707a5d44e15a83ae42e040ac795b91c33a37befd7bea3c5f","finished":false}
```

`sceneHash` identifies the canonical scene and `hash` identifies the simulation snapshot at `tick`. A replay or drawing failure reports `ok: false`, `tick` and `error`. Correct the file and save again. Restoring the active scene after a failed edit emits one success line with the current state and leaves the game and recording untouched.

## Record and reproduce the round

Choose a new recording filename. Close the window after playing, then run the second command with the last successfully applied scene.

```sh
dotnet run -- play --renderer sdl --scene data/level.json --watch true --record round.json
dotnet run -- run --scene data/level.json --replay round.json
```

If the last edit failed, restore the previous valid file first. The recording contains its scene hash and the inputs for the current round. Keep the matching scene for replay.

## What happens on save

- The player polls about every 125 ms and waits for two identical reads. Replacing the file by rename works. Missing or locked files are retried. A timestamp change, identical save or equivalent JSON such as a whitespace edit has no effect.
- The player builds a fresh game from one snapshot of the file using the original seed. It replays the inputs from tick zero in short batches. Window events and close requests continue. Live controls and time are suspended during catch-up. The replay produces no sound.
- The final frame is checked and the file is read again before installing the game, recording and metadata together. If the file changed, the candidate is discarded. Failed edits leave the previous round intact.
- If the new scene ends earlier, inputs stop at its final tick. If the previous scene had ended but the new one has not, play can continue. Restart uses the new scene. Pause and mute survive the edit. SUNPOST also replays inputs from a loaded save and rejects saves from a different scene.
- Watching keeps inputs in memory even without `--record`. Only the scene is watched. Changes to code, images, input bindings, sounds and fonts require relaunching the player.

## Custom games

Supply `GameCli.LoadSceneText` to construct a new game from the provided JSON string and seed. Use the same initialization as the normal loader. Supply `PlaySession.Replace` to update the game and input tape held by the session, reset interpolation and start sound rules against the new game. Prepare any fallible resources before replacing either reference. The four templates include these hooks.
