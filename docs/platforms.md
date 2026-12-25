# Windows and Linux replay checks

## Select a build

Use the .NET 10 SDK. Each sample or generated game targets one framework per build. The default is `net10.0-windows` on Windows and `net10.0` on Linux. The CLI uses the same registration, scene loading, simulation and inspection code in both builds.

| Operation | Windows desktop | Headless |
| --- | --- | --- |
| Startup without arguments | Start play | Print help |
| `describe`, `validate`, `run`, `verify`, `inspect`, `snapshot`, `trace`, `diff`, `report` | Yes | Yes |
| `frame` (starter and RELAY) | Yes | Yes |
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

In a generated starter or RELAY project, run these commands on Windows or Linux.

```sh
dotnet run -- frame --replay data/win.json --ticks 15
dotnet run -- frame --replay data/win.json --ticks 15 --entity player
dotnet run -- frame --replay data/win.json --ticks 15 --at 640,380
```

The response is a single JSON line. Each command has a zero-based draw index, a color in `#AARRGGBB`, screen-space bounds, optional entity and name, and local geometry. The six transform values are the two columns of the linear transform in row order followed by translation (`M11 M12 M21 M22 M31 M32`). Clip polygons are in screen space. Coordinates are reported to three decimal places. A command entirely outside the viewport or its clips has `visible: false`. Later commands may cover a visible command.

Without `--at` commands appear in draw order. Supply a point in logical screen pixels to get covering shapes from the top down. Text uses its reference box (`referenceBoxOnly`). Sprites use the destination rectangle including transparent pixels (`ignoresTransparentPixels`). Combine `--entity`, `--name` and `--at` to narrow the results. Paging applies after filtering. The default limit is 100. Keep the filters and use the `next` value as the new `--from` and `--limit` options until `remaining` reaches zero.

To expose the command, set `GameCli.DrawFrame` to a callback that calls `frame.Begin(width, height)`, records the drawing and disposes its scopes. The CLI calls `End`, checks entity IDs and compares simulation hashes. A change exits with code 3. If the game cannot save a snapshot the response includes `hashChecked: false`. For Windows playback reuse a `Frame2D`, call the same callback and `End`, then call `FrameRenderer.Draw`. The optional image resolver supplies caller-owned sprite images. See `RelayFrame.cs` and `DemoFrame.cs`.

CI compares seven JSON responses byte for byte and checks Windows pixels against commit `10de1aeaa4578de7cdbba49bb34f2ff1e1076e04`. Run `dotnet run --project tests/PlatformProbe -c Release -- frame-cost` to measure 10,000 sprite commands after warm-up. The probe reports median time per frame and total allocations across the measured iterations.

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
