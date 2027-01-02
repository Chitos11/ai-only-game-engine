# Windows and Linux replay checks

## Select a build

Use the .NET 10 SDK. Each sample or generated game targets one framework per build. The default is `net10.0-windows` on Windows and `net10.0` on Linux. The CLI uses the same registration, scene loading, simulation and inspection code in both builds.

| Operation | Windows desktop | Headless |
| --- | --- | --- |
| Startup without arguments (templates) | Start SDL play | Start SDL play on a desktop |
| `describe`, `validate`, `run`, `verify`, `inspect`, `snapshot`, `perf`, `trace`, `diff`, `report` | Yes | Yes |
| `frame`, `input` (all four templates) | Yes | Yes |
| `render` (all templates) | D3D12 on x64 | Vulkan on Linux x64, D3D12 on Windows x64 |
| `sound` (RELAY, SUNPOST, SKYWAY) | Yes | Yes |
| `play`, `play --record` | All games | All games on a desktop |
| `capture`, Windows Forms, D3D11 | Available | Excluded |

### Interactive window

Use [`play --drive FILE`](drive.md) to test mapped keyboard, pointer, text and virtual pad input on a desktop. The same guide shows how to replay settings across restarts. See [saving progress](saves.md) for a counter that records time away and retries writes.

On a Linux or Windows x64 desktop run `dotnet run --project samples/Relay -- play --record round.json`.
SDL is the default. Use `--help` to list commands. Without a display use
`render --out frame.png`. The SDL window needs Vulkan on Linux or D3D12 on Windows.
VSync is on by default. Request `--vsync false` for immediate presentation. Check `driver`,
`device`, `vsync` and any `warnings` on exit. Alt+Enter toggles borderless fullscreen.
Alt+F4, Ctrl+C or SIGTERM closes the SDL window and saves the last round. A second signal
during shutdown terminates immediately. A new recording becomes visible only after the write
finishes. Losing focus pauses simulation and clears held keys and pending clicks. With VSync on,
the SDL window waits only until 90% of the reported refresh period has elapsed (60 Hz if unknown).
This includes time spent presenting and leaves room for late wakeups when the driver sets the pace.
Immediate mode has no software cap.

On Windows, `capture` uses the same PNG writer and text diagnostics as `render`. Choose the
original window or capture with `--renderer winforms` in starter, RELAY and SUNPOST, or
`--renderer auto|gpu|warp|cpu` in SKYWAY. Passing only `--shader` selects SKYWAY's `auto`.
An SDL startup error suggests the appropriate Windows option. The game exits with code 2.
Use the default window for live edits, music and `--vsync`.

### Isolated saves

Before testing SUNPOST, set `ENGINE_SAVE_DIR` to the absolute path of an existing, private
test directory. The game reads and writes `AIOnlyGameEngine/Sunpost/journey-v2.json`
under that directory. Relative paths and missing directories cause a save or load error
and leave the player's files alone. Unset the variable to use the same path under
`LocalApplicationData` and load existing saves. Custom games can call `GameStorage.LocalData()`
to resolve the same base directory.

Restart clears the recording. RELAY interpolates actors and SUNPOST interpolates the courier
and camera together. Fraction 0 shows the previous position and 0.5 shows the midpoint.
An uninterpolated window, `frame` and `render` use the current tick. SKYWAY never interpolates.
Pausing, loading, teleporting and restarting discard the old positions. Interpolation only
affects drawing, so a window between ticks can differ from its replay PNG.

The first connected gamepad controls the game until removed. SDL mixes up to 16 WAV effects
on audio demand and drops the oldest voice at capacity. When audio is unavailable, play
continues silently. Click the pause button in SUNPOST or SKYWAY, or use P. SUNPOST uses
`AIOnlyGameEngine/Sunpost/journey-v2.json` under LocalApplicationData on both systems.
Copy that file to the same subdirectory to resume on the other OS with the same scene.
A missing or unwritable data directory produces a notice and play can continue.

### Measure the desktop and check controls

From the repository root with the .NET 10 SDK, use a visible x64 desktop and run

```powershell
dotnet run --project tests/DesktopCheck -c Release
```

The check uses the existing project dependencies. After the first restore it needs no
administrator privileges, extra tools or network service. Append `-- measure` or
`-- controls` to run just one part. The initial 1920×1080 window checks size, focus and
visibility. If prompted, clear other windows and check the display settings, then press
Enter to retry or type `s` to continue. Leave the window visible for up to three minutes.
The Korean checklist then opens RELAY, SUNPOST and SKYWAY through `play --vsync true`.
Press Enter to open each game, try the listed actions, then press Esc and answer each prompt.
Use `y` for working, `n` for a problem (optional one-line note), `s` to skip and `q` to stop.
SUNPOST uses a fresh temporary save directory for this session and removes it on exit.
Keep names, paths and device identifiers out of notes. If the privacy filter rejects a note,
rephrase it or press Enter to omit it. The answer itself has already been saved.

Each run creates a new `desktop-check-<UTC time>.json` in the current directory.
Check `completed` for the end of the session. Each game adds a `plays` entry with its exit code,
`abnormal`, driver, actual VSync and warnings before the first question. An abnormal exit is
shown in the summary and the checklist continues. Skip actions you could not try. Error output
and unrecognized warning details are excluded for privacy.

Inspect `trials` and `memoryTrials` separately. Minimizing, losing focus, detected occlusion
or a different drawable size invalidates a measurement. Some overlays do not take focus or
generate occlusion events. An invalid segment gets one retry while time remains. Read
`retryReason` for the first failure and `reason` for any remaining problem. A time limit sets
`timedOut` and marks remaining segments `Not measured`. The checklist can still complete.

* Two shuffled rounds request VSync on and off at 1920×1080. Compare `requestedVsync` with
  the actual `vsync`. A mismatch keeps the measurements with `unsupported: true` and a null
  verdict. It is counted separately and does not trigger a retry.
  Each scene warms up for 300 ms, then samples for two seconds. The synthetic scenes draw
  10,000 sprites with one image (`single`), two alternating images (`alternating`) or
  64 images in sequence (`cycle64`). The overdraw scenes overlap 50 half-screen translucent
  sprites or gradients. Game scenes advance one tick of the matching `win.json` per frame, looping as needed.
* Before timing the first `cycle64` trial, the same device renders the frame and a reference
  with one white texture tinted per sprite. `cycle64Check` records `comparedPixels`,
  `differentPixels` and the largest absolute RGBA channel difference (`maxDifference`).
  Each pixel counts once. A difference above 1 fails the image check and valid `cycle64`
  trials, even on a software device. A null check means the comparison did not run.
* `intervalMs` measures consecutive submissions including pacing and driver waits.
  `cpuMs` measures main-thread CPU time for input replay, drawing and submission before pacing.
  OS thread timers can be coarse, especially on Windows. `drawCalls` counts 2D batches and 3D
  draws, excluding the final blit. Read the median, nearest-rank p95 and p99, and maximum.
  `startBytes` and `endBytes` are informational process working sets. Missing values have reasons.
  GPU execution time is unavailable. The interval does not measure physical scanout.
* Windows also runs the same game scenes through `GameWindow.Refresh` with the same pacing
  requests. This includes the existing paint and double buffering. Native draw count and
  compositor VSync are unknown. Keep these costs separate from SDL timings.
* Only `reference: true` can produce a timing verdict (Windows, i7-10700, RTX 3070,
  240 Hz, a 1920×1080 drawable and a monitor at least that large). Compare `drawable` with
  the monitor mode in `resolution`. The `gpuDebug` flag records the debug setting used to
  create the SDL GPU device. Leave `ENGINE_GPU_DEBUG` unset for measurements.
  Software rendering sets `software: true`. For immediate mode,
  `pass` requires p99 at most 16.7 ms for the sprite tests or 8.3 ms for games.
  For synchronized games at most 1% of intervals may exceed 1.5 refresh periods
  (`missed`, `missRatio`). The two overdraw scenes are informational.
* Each `memoryTrials` entry draws SKYWAY or alternating textures continuously in one SDL window
  for ten seconds with VSync requested off. Working set samples are independent of frame rate.
  The first two seconds are discarded. On the reference PC, `memoryPass` allows the median
  from 9 to 10 seconds (`finalBytes`) to exceed the median from 2 to 3 seconds (`initialBytes`)
  by up to 10%. Both intervals exclude the upper endpoint. Timing rounds have no memory verdict.

CI uses `-- measure --quick` at 320×180 with three frame intervals, one-second memory trials
and a separate covered-window probe. `-- controls --answers-only` tests input and saving without opening the games.
Neither mode certifies hardware performance or physical controls.

### Measure 3D rendering

From a fresh checkout, use the .NET 10 SDK on a visible x64 desktop with the graphics
requirements above. Run this command from the repository root.

```sh
dotnet run --project tests/DesktopCheck -c Release -- scene3d
```

Leave the window uncovered and in focus for up to 90 seconds after launch. The tool
generates the models and 1024×1024 textures in temporary storage. It writes one
`desktop-check-*.json` in the current directory and prints a Korean verdict and file name.
The 85-second sampling deadline includes setup and retries. The last five seconds allow
for finishing a pending frame, closing the window and saving the result.

* `scene3D.swatches` checks 600 alternating MASK model centres and 1,500 sprites on the
  selected adapter. `scene3D.shadow` compares 193×193 pixels against the bundled reference.
  At most 0.5% of shadow pixels may differ by more than two channel levels. Either image
  failure fails the check regardless of speed. The JSON contains counts and maximum
  differences. The tool saves no screenshots.
* `scene3D.load` counts the 500 model instances and their triangles separately from
  the two-triangle receiving floor. All 501 draws cast shadows. `modelReadMs` measures
  loading and decoding, `uploadMs` covers the first submission of each model including
  lazy geometry and texture uploads and pipeline creation, and `firstDrawMs` covers the
  rest of that first frame through synchronized readback. These are wall times.
* Each of two shuffled rounds includes immediate `shadow` and `plain` trials,
  a synchronized `paced` trial with shadows and immediate `Skyway` with shadows.
  `shadowCostMs` gives the p95 interval difference (on minus off) per round. `missRatio`
  uses the display refresh rate when available. SDL GPU exposes no timestamps here.
  `gpuMs` stays null and the immediate presentation interval captures the slower side
  of CPU and GPU work.
* Only the reference Windows PC above at 1920×1080 receives a performance grade.
  Both `shadow` rounds must reach p95 ≤ 16.7 ms for both interval and CPU time.
  Window problems trigger one retry. Incomplete or timed-out measurements, software
  devices and other PCs have no performance verdict. `scene3d --quick` uses a 320×180
  test window and deliberately covers a separate trial to check detection.
* `scene3D.cpu` reports short and long diagonal raycasts through a 6,000-body 2D world
  and the winning SKYWAY replay in microseconds per call or tick. These extra checks
  have a combined five-second budget and no speed threshold.

### Run a replay

From the repository root, run the same command on either system.

```sh
dotnet run --project samples/Relay -- run --replay samples/Relay/data/win.json
```

Use `EngineHeadless` to override the default. The first command runs headless on Windows. The second cross-compiles the Windows target on Linux. Running that target requires the Windows .NET Desktop Runtime. Each target has separate outputs, compiler intermediates and NuGet assets. No clean or `-f` is needed.

```sh
dotnet run --project samples/Relay -p:EngineHeadless=true -- --help
dotnet build samples/Relay -p:EngineHeadless=false
```

Use [render](offscreen-gpu.md#save-a-png) for an offscreen PNG on either OS. For all four templates the SDK carries `gpu/` and `fonts/`. The generated project contains both `lib/native/linux-x64` and `lib/native/win-x64`. Build and publish select only the target's two native files. An explicit runtime identifier takes precedence. Keep the SDL notices and the font license and notice with each copy. The distribution supports x64 only. No arm64 or macOS native files are included.

The generator runs on `net10.0` everywhere. It carries desktop assemblies as template data under `windows/`. Keep the generated source, `Directory.Build.props`, `lib/` and `data/` together when switching systems. Rebuild from source on the destination. Use `*.Windows.cs` for presentation code and `#if WINDOWS` at the binding site. A headless game leaves `lib/windows/` out of its output. With `--modules action2d`, physics runs on either OS. See [module support](action2d.md).

## Measure CPU cost

Run `perf [--scene FILE] [--replay FILE] [--ticks N] [--from TICK]` on either platform. To profile SUNPOST, run this command from the repository root.

```sh
dotnet run --project samples/Sunpost -c Release -- perf --replay samples/Sunpost/data/win.json
```

As with `run`, the default length is the replay length, or zero without a replay. Inputs after the recording are neutral. Use at most 10,000 ticks per pass. For longer recordings select a prefix with `--ticks`. A finished game stops early.

Add `--from 51 --ticks 100` to run 100 ticks and sample steps 51 through 100. Snapshot and draw still use multiples of ten and the final tick. `from` is the inclusive start (zero by default) and `to` is the actual final tick. A negative start or a start beyond the final tick is an error.

The first pass warms up the same replay, including all sampled frames. If there are fewer than 700 samples, the engine repeats the last snapshot and optional draw without stepping. It stops starting extra samples at 700 total or after two seconds of extra work, whichever comes first. One sample can run past the time budget. The engine then reloads the game and replay with fresh counters. Only this second pass contributes to the statistics.

The single JSON line includes the final `tick`, entity count, state `hash`, OS, process architecture, .NET version, engine commit (`unknown` when unavailable) and optimization flag. A Debug build adds a warning. Compare matching scenes, seeds, ticks and hashes on the same machine. Alternate several Release runs before and after each change.

* `step` measures each simulation step, excluding input lookup.
* `snapshot` measures saving and hashing every 10 ticks and once at the final tick, including tick zero for an empty run. Unsaveable games give a `snapshotReason` instead. A missing final hash means the final state could not be saved.
* `draw` measures only the optional `DrawFrame` callback at those same ticks. As in a window, `Frame2D.Begin` clears the list while retaining the capacity built up during warmup. The state guard and validation run outside the sample on both passes. No window, GPU rendering or audio playback is involved.

Failures use the same diagnostic format as `run`. Check stderr for scene locations, option errors and the failing update tick. Error messages and stack traces can contain paths. Redact them before sharing.

Each metric gives the sample `count`, arithmetic `meanUs`, `medianUs`, nearest-rank `p95Us`, `maxUs` (elapsed microseconds) and `allocatedBytes` (mean managed bytes allocated on the calling thread). Empty metrics use zeros. Allocations are usually more stable than timings. Scheduling, JIT compilation and garbage collection affect elapsed time. These measurements have no timing thresholds and are independent of `verify`.

## Query input

Run these commands in a generated SUNPOST project. On either OS the CLI samples one tick without a window, a connected controller or a scene load.

```sh
dotnet run -- input
dotnet run -- input --keys D,Space
dotnet run -- input --keys Pad.A --stick Pad.LeftX=0.7
dotnet run -- input --input data/input.json --keys Up
```

`input` lists the bindings and reports controls shared by different actions in `overlaps`. A sample adds the active buttons, pressed and released edges, axis values and the resolved game `input`. For D and Space, SUNPOST returns `{"x":1,"jump":true}` in that field. The sample starts from a neutral state. Use comma-separated names for keys and pad buttons and comma-separated assignments for sticks. Stick values are normalized to [-1, 1] after the controller dead zone. Positive Y points down.

Edit `data/input.json` to change controls. For example, replace SUNPOST's jump list with `["J"]` and check both J and Space. Update any on-screen instructions separately. The file uses `format` 1. Each button has a nonempty list of keys or pad buttons. Each axis has nonempty `negative` and `positive` lists and an optional `stick`. A key cannot drive both directions of one axis. Use the exact names in `describe.inputBindings`. The separate `describe.input` schema describes resolved replay input.

| Template | Movement | Other keyboard defaults |
| --- | --- | --- |
| starter | D or Right | R restarts, Escape closes |
| RELAY | WASD or arrows | M toggles sound, R restarts, Escape closes |
| SUNPOST | A/D or Left/Right | Space or Up jumps, P pauses, M toggles sound, F5 saves, F9 loads, R restarts, Escape closes |
| SKYWAY | WASD or arrows | P pauses, M toggles sound, R restarts, Escape closes |

The d-pad mirrors the arrow directions for movement. The three games with axes also accept the left stick. Pad A jumps in SUNPOST. Pad Start pauses, X toggles sound, the left and right shoulders save and load where supported, Y restarts and Back closes.

Each tick uses held keys plus presses since the last tick, so a short tap lasts one tick. Button edges compare the combined action with its previous state. Opposing directions cancel and multiple keys on one side count once. A nonzero digital direction wins, otherwise the stick supplies the axis. The templates convert magnitudes of 0.5 or more to signed unit steps.

`validate` and `play` check the default file and required action names. Invalid settings produce exit 2 before a window opens. Use `input --input FILE` for a temporary alternative. The resolved simulation input is recorded in replays. Binding edits leave scene and state hashes unchanged. Games without a registered input profile retain their original command set.

Each profile load also runs the conversion with no keys held and all axes at zero. This catches a missing `dash` in `state.Down("jump") || state.Down("dash")`, even for `input --keys Space`. A neutral sample cannot reach every conditional branch. For example, `state.Down("jump") && state.Down("dash")` only checks `dash` when jumping. Declare every required action in the profile, including names used only in window callbacks, and keep the conversion free of side effects.

On Windows, `GameWindow.WithControls` checks `restart` and `close` before creating the window. Alt+F4 always closes it, even if Alt or F4 has a game binding. The window reads a connected pad every tick. On disconnect it clears pad input immediately and checks for reconnection every two seconds of host time. Keyboard input continues every tick.

## Query a frame

Run the same command in any generated project on either OS.

```sh
dotnet run -- frame --replay data/win.json --ticks 15 --groups true
dotnet run -- frame --replay data/win.json --ticks 15
dotnet run -- frame --replay data/win.json --ticks 15 --at 640,380
dotnet run -- frame --replay data/win.json --ticks 15 --detail true
```

Start with `--groups true`. The `groups` array combines commands with the same `entity` and `name` in first-drawn order, including one group for untagged commands. Each row gives `count`, `visibleCount`, the union of visible commands' full `bounds` (null if none), and all `texts` in draw order. `--entity`, `--name` and `--at` filter the members. Paging then counts groups. Replace `--groups true` with `--name NAME` or `--entity ID` and `--detail true` to inspect individual commands. Using `--groups` and `--detail` together is an input error.

The response is a single JSON line. Each command gives its zero-based draw index, kind, screen bounds and `#AARRGGBB` color. An omitted `visible` means true. Missing `entity`, `name`, `text` and `image` fields mean the command has no corresponding value. Zero-sized shapes and shapes fully outside the viewport or clips carry `visible: false`. Visibility ignores occlusion by other commands.

Use `--detail true` for local geometry, stroke, dashes, gradient stops, font and sprite data, rendering options and explicit visibility. Coordinates use logical pixels and are rounded to three decimal places for output. The transform lists `M11 M12 M21 M22 M31 M32`. Clips are polygons in screen space. Omitted smoothing and sampling options inherit the host's defaults.

Commands appear in draw order. With `--at X,Y` the command list runs from the top down. Point queries and `topAt` ignore contact that leaves zero drawable area after transforms, clipping and viewport intersection. Local rectangles and polygons include left and top edges and exclude right and bottom edges. A shared tile edge selects only one tile. Text uses the reference box and sprites use their entire destination rectangle, including transparent pixels. Combine `--entity`, `--name` and `--at` to filter. Paging applies after filtering. Keep the filters and replace the `--from` and `--limit` options with the values in `next` until `remaining` reaches zero. The default limit is 100.

- In SUNPOST use `frame --entity courier` for the bundled player or `frame --name player` for the role. Always use the exact entity ID from the scene. Try `frame --at 840,40` for the pause button.
- In SKYWAY, `frame --at 512,300` selects the single `scene3d` image. No 3D rendering takes place during a query and individual 3D objects cannot be picked. The SDL host supplies the image during play and render. Windows capture uses SDL by default and the original view when selected explicitly.
- Headless queries use the unpaused view with no pointer, no user notification and sound enabled. Game-driven instructions and results still appear.

Set `GameCli.DrawFrame` to a callback that calls `frame.Begin(width, height)`, records commands and disposes its scopes. The CLI calls `End`, checks entity IDs and compares simulation hashes. A change exits with code 3. If the game cannot save a snapshot the response includes `hashChecked: false`. For Windows playback reuse a `Frame2D`, call the same callback and `End`, then call `FrameRenderer.Draw`. Resolved images and fonts remain caller-owned. See `CityFrame.cs` for grouped styles and `SkyFrame.cs` for the flat scene image.

## Check sound requests

See [music and offline audio](music.md) for scene entry sounds, music checks, streaming, player levels and `sound --out mix.wav`. A music selector requires registered state and runs at initialization and after every step.

Run these commands in a SUNPOST project. The first returns the first three requests for a letter pickup. The second checks all eight through tick 410.

```sh
dotnet run -- sound --scene data/level.json --replay data/win.json --ticks 410 --name letter --from 0 --limit 3
dotnet run -- verify --replay data/win.json --checks data/checks.json
```

`sound` prints one JSON line. Each entry in `sounds` has a completed update's `tick` and a `name`. Requests keep their original order, including duplicates within a tick. The `total` and `counts` fields cover the full run. The optional `--name` filter determines `matched` before paging. Start at zero and request up to 100 entries by default. Use the flags in `next` with the same replay and filter to continue.

```json
[{ "tick": 410, "sound": [{ "name": "letter", "count": 8 }] }]
```

Each count sums **playback requests** from the start through the given tick. Zero means there were no requests. Muting, a missing device or a later sound interrupting playback can change what you hear. A mismatch exits with code 1 and reports the path (such as `sound[0].count`), expected and actual counts, and `lastTick` if there was a request. An unknown name in a query or check is an input error (2).

Register a `SoundProfile` on `GameCli.Sounds`. Its factory captures the initial counter once per session. In the window start a fresh session on restart or load and play the list returned by `Collect()` after each step. The CLI uses the same rule. Keep state changes out of the rule. Unregistered emissions and detected mutations exit with code 3.

The guard checks the tick on every call. For games that support snapshots, it compares registered state hashes before and after initialization. The CLI also checks every update in `sound` and in each `verify` case with a sound or music condition, including ticks between checkpoints. The first change stops that replay with the offending tick and `phase` set to `sound`. The window also compares hashes on scene entry, at tick 1, on whole seconds and on the final update. This schedule is the same with or without music. Games with unregistered state can still run without the hash check if they omit the music selector.

SUNPOST maps names to files in `data/sounds.json` with `{"format":1,"sounds":{"letter":"pickup.wav"}}`. Supply each registered name exactly once. Use relative paths under the manifest directory without parent components or symbolic links. Match the case of every file and folder on disk, even on Windows. Both builds include WAVs. Both builds embed SDL shaders. The Windows desktop build also includes editable HLSL. The shared validator checks RIFF/WAVE chunks, uncompressed PCM (format 1) and nonempty data containing complete sample frames. Unknown chunks may include padding. Invalid files fail `validate` and desktop `play` with code 2 and a location such as `$.sounds.letter`. Use `describe` to see the manifest and check schemas. The starter has no profile or `sound` command.

## Verify a frame

Each checkpoint in a `verify --checks` file or a `verify --cases` entry (file or inline array) requires a tick and at least one of `expect` (nonempty object), `frame` (nonempty array), `scene` (name), `sound` (array for games with registered sounds) or `music` (name or null for games with a sound profile). See [SUNPOST's example](../samples/Sunpost/data/checks.json). Each frame condition selects an `entity`, a `name`, or both. Both selectors must match when supplied. The case's `entity` and the CLI's `--entity` only narrow the state inspection.

| Condition | Requirement | Actual value on failure |
| --- | --- | --- |
| `visible` | At least one command is visible for true. None may be visible for false. | Boolean |
| `text` | One visible text command matches the whole string, including spaces and case. | Visible strings in draw order |
| `inside` | All nonempty commands' screen bounds before clipping fit in the supplied `x, y, width, height` rectangle. | First offending command index and bounds |
| `topAt` | The topmost command at `x, y` across the whole frame matches the selectors. | Its index, entity and name, or null if nothing covers that point |

Supply at least one condition per selector. Only `visible: false` succeeds for an absent target. Other checks report `missing: true` in that case. The first mismatch reports the tick, a path such as `frame[1].text`, expected and actual values and exits with code 1. Missing drawing support is an input error (2). The CLI records the frame once per checked tick. A detected state change during drawing is a game error (3). A case-specific failure leaves the other cases runnable.

Screen checks use the draw list and text reference boxes. They cannot verify glyph overflow, colors or pixel equality. Compare PNGs from the same renderer for pixel-level regressions.

CI compares 15 detailed JSON responses, four group summaries and successful and failing screen checks across both systems. Windows compares seven RELAY and starter captures against `10de1aeaa4578de7cdbba49bb34f2ff1e1076e04`, and SUNPOST and SKYWAY captures including transient UI against `69ae2b33469d6cb8a09e1e024b89afe4c1e8ac02`. Only the RELAY key hint and the SUNPOST title and envelope areas may differ. The Windows render artifact contains crops with the old view, new view and changed pixels from top to bottom. Run `dotnet run --project tests/PlatformProbe -c Release -- frame-cost` to measure 10,000 sprite commands after warm-up. The probe reports median time per frame and total allocations across the measured iterations.

## What matched

We compared Windows x64 with Ubuntu 24.04 x64 under WSL, both on .NET 10.0.16 in Release. The exact guarantee covers only the bundled scenes, recordings and seeded test below in the compared configurations. CI repeats these checks on the Windows and Ubuntu x64 runners. A mismatch fails the build. No tolerance is applied.

| Case | Last tick | Compared frames including tick 0 |
| --- | ---: | ---: |
| RELAY win / hit | 535 / 56 | 536 / 57 |
| SUNPOST win / fall | 410 / 103 | 411 / 104 |
| SKYWAY win / fall | 380 / 87 | 381 / 88 |
| Random streams `loot` and `spawn`, seed 314159 | 600 | 601 |

All 2,178 required frames matched, including inputs, state hashes and registered values. The checks also require matching trace conditions and endings. The [Windows v2 recording](../tests/PlatformProbe/relay-windows.json) used the RELAY window's step callback with D held until impact. Linux accepted it without overrides or warnings and reproduced the v1 collision at tick 56.

The [test-only probes](../tests/PlatformProbe/Program.cs) record observations in registered components. The following two results are measurements. CI prints the first changed tick, field and values if they diverge and still requires valid, complete traces.

- **Physics2D** matched for 601 frames. A rotating crate hits a frictional floor and a hinged pendulum swings for 600 steps at 60 Hz. The trace includes positions, velocity, angles and the collision count. It measures those values only. The solver's internal state is outside the snapshot.
- **Camera2D** matched for 601 frames. A moving target and changing half-life exercise `FollowSmooth` and `MathF.Pow`. The trace contains the camera center and projected target.

Other inputs, scenes, solver configurations, floating-point environments, runtime versions and CPU architectures such as ARM have no general equality guarantee. We did not compare ARM, macOS, rendered pixels, device input timing or audio.

## Repeat the comparison

Use the same revision on both machines. Run from the repository root with Python 3 and the .NET SDK. Use `python3` where that is the Python executable. Use a new output directory for each recording.

```sh
dotnet build GameEngine.slnx -c Release
dotnet test tests/Engine.Tests -c Release --no-build
python tests/check_platform.py samples
python tests/check_platform.py projects
python tests/check_platform.py record artifacts/traces
```

The projects check builds four templates plus a SUNPOST action2d consumer outside the repository. Compare the printed digests. They cover all relative file names and the exact bytes of all non-DLL files, including line endings. The check runs a physics step in the generated action2d build.

Place only the resulting JSONL files under `artifacts/windows-traces` and `artifacts/linux-traces` on one machine. CI retains these test traces for one day. Run `python tools/gpu_fonts.py` and `python -B tests/check_render.py local artifacts/projects` after the Release build to test standalone PNGs in a fresh staging folder. Linux needs Vulkan. The CI jobs exchange pristine generated folders through run-specific cross-OS caches. Each receiving job verifies the complete digest, copies the projects outside the repository, disables NuGet sources, publishes and runs them. Public render artifacts contain PNGs only. Use the comparison script for all nine traces or the CLI for an individual pair.

```sh
python tests/check_platform.py compare artifacts/windows-traces artifacts/linux-traces
dotnet run --project samples/Relay -- diff --before artifacts/windows-traces/Relay-hit.jsonl --after artifacts/linux-traces/Relay-hit.jsonl
```

The script checks exact counts and verifies that changing just the RELAY speed at tick 1 triggers exit 1. For a mismatch, compare the first divergent tick with the preceding tick. A malformed or incomplete trace fails even for the two observational probes. Use only synthetic public data in CI. Traces can contain inputs, seeds and scene values.
