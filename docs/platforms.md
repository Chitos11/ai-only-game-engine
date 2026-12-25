# Windows and Linux replay checks

## Select a build

Use the .NET 10 SDK. Each sample or generated game targets one framework per build. The default is `net10.0-windows` on Windows and `net10.0` on Linux. The CLI uses the same registration, scene loading, simulation and inspection code in both builds.

| Operation | Windows desktop | Headless |
| --- | --- | --- |
| Startup without arguments | Start play | Print help |
| `describe`, `validate`, `run`, `verify`, `inspect`, `snapshot`, `trace`, `diff`, `report` | Yes | Yes |
| `frame` (all four templates) | Yes | Yes |
| `play`, `play --record`, `capture` | Yes | Hidden from help, exit 2 if requested |
| Windows Forms, audio output and D3D11 | Available | Excluded |

From the repository root, run the same command on either system.

```sh
dotnet run --project samples/Relay -- run --replay samples/Relay/data/win.json
```

Use `EngineHeadless` to override the default. The first command runs headless on Windows. The second cross-compiles the Windows target on Linux. Running that target requires the Windows .NET Desktop Runtime. Each target has separate outputs, compiler intermediates and NuGet assets. No clean or `-f` is needed.

```sh
dotnet run --project samples/Relay -p:EngineHeadless=true -- --help
dotnet build samples/Relay -p:EngineHeadless=false
```

The generator runs on `net10.0` everywhere. It carries desktop assemblies as template data under `windows/`. Keep the generated source, `Directory.Build.props`, `lib/` and `data/` together when switching systems. Rebuild from source on the destination. Use `*.Windows.cs` for presentation code and `#if WINDOWS` at the binding site. A headless game leaves `lib/windows/` out of its output. With `--modules action2d`, physics runs on either OS. See [module support](action2d.md).

## Query a frame

Run the same command in any generated project on either OS.

```sh
dotnet run -- frame --replay data/win.json --ticks 15
dotnet run -- frame --replay data/win.json --ticks 15 --at 640,380
dotnet run -- frame --replay data/win.json --ticks 15 --detail true
```

The response is a single JSON line. Each command gives its zero-based draw index, kind, screen bounds and `#AARRGGBB` color. An omitted `visible` means true. Missing `entity`, `name`, `text` and `image` fields mean the command has no corresponding value. Zero-sized shapes and shapes fully outside the viewport or clips carry `visible: false`. Visibility ignores occlusion by other commands.

Use `--detail true` for local geometry, stroke, dashes, gradient stops, font and sprite data, rendering options and explicit visibility. Coordinates use logical pixels and are rounded to three decimal places for output. The transform lists `M11 M12 M21 M22 M31 M32`. Clips are polygons in screen space. Omitted smoothing and sampling options inherit the host's defaults.

Commands appear in draw order. With `--at X,Y` the response lists the objects covering that point from the top down. Text uses the reference box and sprites use their entire destination rectangle, including transparent pixels. Combine `--entity`, `--name` and `--at` to filter. Paging applies after filtering. Keep the filters and replace the `--from` and `--limit` options with the values in `next` until `remaining` reaches zero. The default limit is 100.

- In SUNPOST, `frame --entity player` selects the bundled scene's `courier`. The response keeps the real entity ID. Use scene IDs for custom `--scene` files, or `--name player` to select the role. Try `frame --at 840,40` for the pause button.
- In SKYWAY, `frame --at 512,300` selects the single `scene3d` image. No 3D rendering takes place during a query and individual 3D objects cannot be picked. The Windows view supplies the image during play and capture.
- Headless queries use the unpaused view with no pointer, no user notification and sound enabled. Game-driven instructions and results still appear.

Set `GameCli.DrawFrame` to a callback that calls `frame.Begin(width, height)`, records commands and disposes its scopes. The CLI calls `End`, checks entity IDs and compares simulation hashes. A change exits with code 3. If the game cannot save a snapshot the response includes `hashChecked: false`. For Windows playback reuse a `Frame2D`, call the same callback and `End`, then call `FrameRenderer.Draw`. Resolved images and fonts remain caller-owned. See `CityFrame.cs` for grouped styles and `SkyFrame.cs` for the flat scene image.

CI compares 15 detailed JSON responses byte for byte. Windows compares seven RELAY and starter captures against `10de1aeaa4578de7cdbba49bb34f2ff1e1076e04`, and SUNPOST and SKYWAY captures including transient UI against `69ae2b33469d6cb8a09e1e024b89afe4c1e8ac02`. Run `dotnet run --project tests/PlatformProbe -c Release -- frame-cost` to measure 10,000 sprite commands after warm-up. The probe reports median time per frame and total allocations across the measured iterations.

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

Place only the resulting JSONL files under `artifacts/windows-traces` and `artifacts/linux-traces` on one machine. CI retains these test traces for one day. No binaries are uploaded. Use the comparison script for all nine traces or the CLI for an individual pair.

```sh
python tests/check_platform.py compare artifacts/windows-traces artifacts/linux-traces
dotnet run --project samples/Relay -- diff --before artifacts/windows-traces/Relay-hit.jsonl --after artifacts/linux-traces/Relay-hit.jsonl
```

The script checks exact counts and verifies that changing just the RELAY speed at tick 1 triggers exit 1. For a mismatch, compare the first divergent tick with the preceding tick. A malformed or incomplete trace fails even for the two observational probes. Use only synthetic public data in CI. Traces can contain inputs, seeds and scene values.
